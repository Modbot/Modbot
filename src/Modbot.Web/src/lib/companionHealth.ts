import type { Tone } from './status.ts'

/**
 * What the Companions card on the Health page says for each state word a companion reports.
 *
 * The companion sends words, never sentences, so a reworded label here never needs a companion
 * update. A word this file does not know (a newer companion's) is shown as it came, in no colour.
 * Only a problem state carries a tone; everything else is plain text.
 */

export type CompanionWord = { label: string; tone?: Tone }

type Words = Record<string, CompanionWord>

export const LOG_READING: Words = {
  idle: { label: 'Idle' },
  healthy: { label: 'Reading' },
  quiet: { label: 'Quiet' },
  notUnderstood: { label: 'Not understood', tone: 'warn' },
}

export const CLIPS: Words = {
  off: { label: 'Off' },
  waiting: { label: 'Waiting' },
  recording: { label: 'Recording' },
  recordingOlderWay: { label: 'Recording, older way' },
  minimised: { label: 'Window minimised' },
  noWindow: { label: 'No window' },
  nothingRecordedYet: { label: 'Nothing recorded yet' },
  folderUnusable: { label: 'Folder unusable', tone: 'bad' },
  notOnThisMachine: { label: 'Not on this PC' },
  failed: { label: 'Failed', tone: 'bad' },
}

export const MICROPHONE: Words = {
  off: { label: 'Off' },
  notOnThisMachine: { label: 'Not on this PC' },
  getting: { label: 'Getting ready' },
  noModel: { label: 'No voice model' },
  waiting: { label: 'Waiting' },
  listening: { label: 'Listening' },
  noMicrophone: { label: 'No microphone', tone: 'warn' },
}

export const OVERLAY: Words = {
  off: { label: 'Off' },
  on: { label: 'On' },
  couldNotStart: { label: 'Could not start', tone: 'bad' },
  notSetUp: { label: 'Not set up' },
}

/** The word's label, or the word itself when it is new to this site; null when none was sent. */
export function companionWord(words: Words, word: string | null): CompanionWord | null {
  if (!word) return null

  return words[word] ?? { label: word }
}

/** Why a row's states are not the whole story: the one thing that outranks them. */
export type CompanionStanding = 'noReport' | 'paused' | 'turnedOff' | 'closed'

export const STANDING_LABEL: Record<CompanionStanding, string> = {
  noReport: 'No report',
  paused: 'Paused',
  turnedOff: 'Turned off by the moderator',
  closed: 'Closed',
}

export function companionStanding(c: {
  lastHeard: string | null
  paused: boolean
  turnedOff: boolean
  closing: boolean
}): CompanionStanding | null {
  if (!c.lastHeard) return 'noReport'
  if (c.turnedOff) return 'turnedOff'
  if (c.paused) return 'paused'
  if (c.closing) return 'closed'

  return null
}

/** A warning or an error line's level, as its own word. */
export const LEVEL_LABEL: Record<string, string> = { warning: 'Warning', error: 'Error' }
