/**
 * A date of a repeating event that a change to every date cannot keep, as the server's 409 names it:
 * its own changes are lost unless the save is sent again with `agreedToDrop`.
 */
export type DroppedDate = {
  plannedStartsAt: string
  cancelled: boolean
  ownChanges: boolean
}

/** The dates a refused save (an `ApiError`) says it would lose; none for any other answer. */
export function droppedFrom(e: unknown): DroppedDate[] {
  if (typeof e !== 'object' || e === null || (e as { status?: unknown }).status !== 409) return []

  const dates = ((e as { detail?: unknown }).detail as { droppedDates?: unknown } | null)?.droppedDates
  if (!Array.isArray(dates)) return []

  return dates.filter(
    (d): d is DroppedDate =>
      typeof d === 'object' && d !== null && typeof (d as { plannedStartsAt?: unknown }).plannedStartsAt === 'string',
  )
}

/** One line for a date that would be lost: when it was, and what it had of its own. */
export function droppedLine(date: DroppedDate, timeZone: string, locale = 'en-GB'): string {
  const when = new Intl.DateTimeFormat(locale, {
    timeZone,
    weekday: 'short',
    day: 'numeric',
    month: 'short',
    hour: '2-digit',
    minute: '2-digit',
  }).format(new Date(date.plannedStartsAt))

  const lost = [date.cancelled ? 'cancelled' : null, date.ownChanges ? 'own changes' : null].filter((x) => x !== null)
  return lost.length > 0 ? `${when}: ${lost.join(', ')}` : when
}
