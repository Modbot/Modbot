import { useEffect, useState } from 'react'
import { ApiError } from '@/lib/api'
import { calendarApi, type BlueskyPostKind, type CalendarEventInput, type CalendarPreview } from '@/lib/calendar'

/** What the server drew for the form: the cards, or why it could not. */
export type PreviewAnswer = { preview: CalendarPreview | null; error: string | null }

/**
 * The server's drawing of the event as `input` holds it (calendar design §14.2), asked again each
 * time `input` is a new object; null asks for nothing. The form holds this, so the last answer is
 * still on screen when a tab is left and come back to, and an old answer stays until the new one is in,
 * or, when the new one is an error, beside it. `blueskyPost` is which Bluesky post it draws, and a new
 * one asks again.
 */
export function usePreviewAnswer(
  eventId: string | null,
  input: CalendarEventInput | null,
  blueskyPost: BlueskyPostKind = 'reminder',
): PreviewAnswer {
  const [answer, setAnswer] = useState<PreviewAnswer>({ preview: null, error: null })

  useEffect(() => {
    if (!input) return

    let cancelled = false

    calendarApi
      .preview(eventId, input, blueskyPost)
      .then((preview) => {
        if (!cancelled) setAnswer({ preview, error: null })
      })
      .catch((e: unknown) => {
        // The last good drawing stays, so a card's boxes do not vanish while a text is over its limit.
        if (!cancelled) setAnswer((last) => ({ preview: last.preview, error: e instanceof ApiError ? e.message : 'Could not draw the preview.' }))
      })

    return () => {
      cancelled = true
    }
  }, [eventId, input, blueskyPost])

  return answer
}
