/**
 * What the captcha page (`/verify`) says, kept apart from the page so it can be tested without a
 * browser. The states are the ones `/api/captcha` answers with.
 */

export interface CaptchaFailure {
  text: string
  /** Whether the page also says to ask the server's staff. */
  askStaff: boolean
}

export const ASK_STAFF = "Ask the server's staff to let you in."

export const WRONG_LINK: CaptchaFailure = { text: 'This link does not work.', askStaff: false }

export const SCRIPT_FAILED: CaptchaFailure = { text: 'The captcha could not load.', askStaff: true }

export const WIDGET_FAILED: CaptchaFailure = { text: 'The captcha did not work.', askStaff: true }

/**
 * How many times in a row the widget is reset without the member. Each answer sent uses one of the
 * link's five checks, and some widgets hand out a new token at once, so a token that is always
 * refused would otherwise use them all with nobody there.
 */
export const MOST_AUTOMATIC_RESETS = 2

/** Whether the widget may be reset by itself, after this many resets by itself in a row. */
export function mayResetByItself(resetsInARow: number): boolean {
  return resetsInARow < MOST_AUTOMATIC_RESETS
}

/**
 * The ticket in the address, after the `#`, or null when there is none. It is kept there and never
 * in the path or the query, so it reaches no server log, and a reload still has it.
 */
export function ticketFromHash(hash: string): string | null {
  const ticket = hash.replace(/^#/, '')
  return ticket === '' ? null : ticket
}

/** What failed, for a state the server answered with; null for `open` and `done`. */
export function failureFor(state: string): CaptchaFailure | null {
  switch (state) {
    case 'open':
    case 'done':
      return null
    case 'used':
      return { text: 'This link has already been used.', askStaff: false }
    case 'expired':
      return { text: 'This link has expired.', askStaff: true }
    case 'try-again':
      return { text: 'That did not pass. Try again.', askStaff: false }
    case 'check-not-working':
      return { text: 'The captcha check is not working.', askStaff: true }
    default:
      return WRONG_LINK
  }
}

/** What failed when a request got no state back. Too many requests is said in the server's words. */
export function requestFailure(error: unknown): CaptchaFailure {
  const refusal = error as { status?: unknown; message?: unknown } | null

  return refusal?.status === 429 && typeof refusal.message === 'string'
    ? { text: refusal.message, askStaff: false }
    : { text: 'Could not reach Modbot.', askStaff: false }
}
