/** What the date that was clicked allows, for the buttons under an event's details. */
export type DetailDate = {
  /** The event's repeat: 'none' for an event that happens once. */
  repeat: string
  /** The event's state: draft, scheduled, open, finished or cancelled. */
  state: string
  /** The time clicked is one of the event's dates, cancelled or not. */
  hasDate: boolean
  /** That date was cancelled on its own. */
  dateCancelled: boolean
  /** That date has not ended yet. */
  future: boolean
}

export type DetailButtons = {
  edit: boolean
  cancelEvent: boolean
  /** A cancelled date, put back. */
  bringBack: boolean
  /** Edit asks "This date" or "All dates". */
  editAsks: boolean
  /** Cancel asks "This date" or "All dates". */
  cancelAsks: boolean
  /** Delete asks "This date" or "All dates". */
  deleteAsks: boolean
}

/** Which of the date-related buttons and questions an event's details have. */
export function detailButtons(d: DetailDate): DetailButtons {
  const live = d.state === 'scheduled' || d.state === 'open'
  const ownDate = d.repeat !== 'none' && live && d.hasDate && d.future

  return {
    edit: d.state !== 'cancelled',
    cancelEvent: live && !d.dateCancelled,
    bringBack: ownDate && d.dateCancelled,
    editAsks: ownDate,
    cancelAsks: ownDate && !d.dateCancelled,
    deleteAsks: ownDate && !d.dateCancelled,
  }
}

/** What a delete of the whole event takes with it, said under its question; null when the question says it. */
export function deleteWords(repeat: string): string | null {
  return repeat === 'none' ? null : 'Every date of the series will be deleted.'
}

/** What the two answers do when Delete is pressed on one date of a repeating event. */
export const DELETE_CHOICE_WORDS = 'This date cancels only this date. All dates deletes every date of the series.'
