import { useEffect, useState } from 'react'
import { Outcome } from '@/components/settings/fields'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent } from '@/components/ui/dialog'
import { ApiError } from '@/lib/api'
import { calendarApi, type CalendarEvent, type CalendarEventInput, type CalendarOccurrence } from '@/lib/calendar'
import { dateInput } from '@/lib/calendarDate'
import type { CalendarReady } from '@/lib/calendarPlaces'
import { CalendarEventForm } from './CalendarEventForm'

/**
 * The form for one date of a repeating event (calendar design §2.2): the event's own form, filled in
 * from that date and saved as that date's own values, leaving every other date as it is. Times are the
 * browser's own, as everywhere on the page; the server keeps the date by the planned start it names.
 */
export function DateForm({
  event,
  occurrence,
  categories,
  platforms,
  ready,
  pictureUploads,
  vrchatPlus,
  onClose,
  onSaved,
}: {
  event: CalendarEvent
  occurrence: CalendarOccurrence
  categories: string[]
  platforms: string[]
  ready?: CalendarReady | null
  pictureUploads?: boolean
  vrchatPlus?: boolean | null
  onClose: () => void
  onSaved: (saved: { startsAt: Date; endsAt: Date }) => void
}) {
  const [initial, setInitial] = useState<CalendarEventInput | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    calendarApi
      .date(event.id, occurrence.plannedStartsAt)
      .then((answer) => {
        const input = dateInput(answer, Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC')
        if (input) setInitial(input)
        else setError('Could not read the date.')
      })
      .catch((e: unknown) => setError(e instanceof ApiError ? e.message : 'Could not read the date.'))
  }, [event.id, occurrence.plannedStartsAt])

  if (!initial) {
    return (
      <Dialog open onOpenChange={(open) => !open && onClose()}>
        <DialogContent title="Edit date" className="max-w-[560px]">
          <div className="flex flex-col gap-4">
            {error ? (
              <Outcome tone="problem">{error}</Outcome>
            ) : (
              <p className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
                Loading…
              </p>
            )}
            <div className="flex justify-end">
              <Button size="sm" variant="outline" onClick={onClose}>
                Close
              </Button>
            </div>
          </div>
        </DialogContent>
      </Dialog>
    )
  }

  return (
    <CalendarEventForm
      event={event}
      initial={initial}
      categories={categories}
      platforms={platforms}
      ready={ready}
      pictureUploads={pictureUploads}
      vrchatPlus={vrchatPlus}
      date={{ plannedStartsAt: occurrence.plannedStartsAt, onSaved }}
      onClose={onClose}
    />
  )
}
