// The form of one date of a repeating event is the series form (calendar design §2.2). Nothing here
// talks to the server or the page, so the Node test runner can load this file as it is.
import { localInputValue, type CalendarDateInput, type CalendarEventInput, type CalendarOccurrence } from './calendar.ts'

/**
 * What the form of one date starts with: the date as the server answers it (`values`: the series' values
 * with the date's own laid over them), with its times in the browser's own time, as everywhere on the
 * page. The form's time zone is then the browser's too, so the cards draw those times as they read.
 * Fields the server leaves out are blank.
 */
export function dateInput(occurrence: CalendarOccurrence, browserZone: string): CalendarEventInput | null {
  const values = occurrence.values
  if (!values) return null

  return {
    ...values,
    description: values.description ?? '',
    startsAt: localInputValue(new Date(occurrence.startsAt)),
    endsAt: localInputValue(new Date(occurrence.endsAt)),
    timeZone: browserZone,
    languages: values.languages ?? [],
    platforms: values.platforms ?? [],
    tags: values.tags ?? [],
    vrChatTitle: values.vrChatTitle ?? '',
    vrChatDescription: values.vrChatDescription ?? '',
    discordTitle: values.discordTitle ?? '',
    discordDescription: values.discordDescription ?? '',
    googleTitle: values.googleTitle ?? '',
    googleDescription: values.googleDescription ?? '',
    blueskyTitle: values.blueskyTitle ?? '',
    blueskyDescription: values.blueskyDescription ?? '',
    googleColour: values.googleColour ?? '',
    googleShowAs: values.googleShowAs ?? 'free',
    categoryIds: values.categoryIds ?? [],
  }
}

/**
 * What saving the form of one date sends: the date's times as instants, its own words as the form
 * holds them, and the whole form as `values`. The server keeps only what differs from the series, so a
 * field left as it was is sent as it was. Null when a time is not a date and time.
 */
export function dateRequest(plannedStartsAt: string, form: CalendarEventInput): CalendarDateInput | null {
  const starts = new Date(form.startsAt)
  const ends = new Date(form.endsAt)
  if (Number.isNaN(starts.getTime()) || Number.isNaN(ends.getTime())) return null

  return {
    plannedStartsAt,
    startsAt: starts.toISOString(),
    endsAt: ends.toISOString(),
    title: form.title,
    description: form.description,
    values: form,
  }
}
