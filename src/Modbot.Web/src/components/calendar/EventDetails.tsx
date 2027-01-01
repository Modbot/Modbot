import { useEffect, useRef, useState, type ReactNode } from 'react'
import { Popover } from 'radix-ui'
import { Loader2, X } from 'lucide-react'
import { ConfirmDialog } from '@/components/ConfirmDialog'
import { VRChatPermissionMissing } from '@/components/VRChatPermissionMissing'
import { WorldLink } from '@/components/facts'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogFoot } from '@/components/ui/dialog'
import { Checkbox, Outcome } from '@/components/settings/fields'
import { ApiError } from '@/lib/api'
import {
  calendarApi,
  canOpenNow,
  PLACE_LABEL,
  placeStateLabel,
  repeatEveryText,
  STATE_LABEL,
  titleOf,
  worldAt,
  type CalendarEvent,
  type CalendarOccurrence,
  type CalendarInvites,
} from '@/lib/calendar'
import { worldPickApi } from '@/lib/worldLists'
import { sameDay } from '@/lib/calendarGrid'
import { anySending, DESTINATION_LABEL, noChannelPicked, notSetUp, placeLines, type CalendarReady } from '@/lib/calendarPlaces'
import { DELETE_CHOICE_WORDS, deleteWords, detailButtons, type DetailButtons } from '@/lib/calendarDetailButtons'
import { timeOfDay } from '@/lib/format'
import { openInstance } from '@/lib/subject'
import { dateAt, type Spot } from './entry'
import { FillInShown } from './FillInText'
import { EventResults } from './EventResults'
import { NextGame } from './NextGame'
import { NotSetUp } from './NotSetUp'
import { TwitchLines } from './TwitchLines'
import { SHEET, useMedia } from './phone'
import { PopoverPortal } from '@/components/ui/dialog-portal'

const longDay = new Intl.DateTimeFormat(undefined, { weekday: 'long', month: 'long', day: 'numeric' })

/** How often an open event is read again while something on it is being sent. */
const LOOK_AGAIN_MS = 4000

/**
 * The event's state, and where it was made when that was VRChat (calendar design §12). A date
 * cancelled on its own (`dateCancelled`) reads as cancelled whatever the event's state.
 */
export function StateBadge({ event, dateCancelled = false }: { event: CalendarEvent; dateCancelled?: boolean }) {
  const state = dateCancelled ? 'cancelled' : event.state

  return (
    <span className="inline-flex flex-wrap gap-1">
      <Badge variant={state === 'open' ? 'ok' : state === 'cancelled' ? 'destructive' : state === 'draft' ? 'outline' : 'secondary'}>
        {STATE_LABEL[state] ?? state}
      </Badge>
      {event.madeOnVRChat && <Badge variant="outline">VRChat</Badge>}
    </span>
  )
}

/** A place and its state. One being sent turns, so it never reads as stuck. */
export function PlaceBadge({
  place,
  state,
  sendAt,
}: {
  place: CalendarEvent['places'][number]['place']
  state: CalendarEvent['places'][number]['state']
  /** Bluesky only: when its post goes. A time still to come stops the turning. */
  sendAt?: string | null
}) {
  const label = placeStateLabel(place, state, sendAt)

  return (
    <Badge variant={state === 'failed' ? 'destructive' : state === 'published' ? 'secondary' : 'outline'}>
      {state === 'waiting' && !label.startsWith('Waiting until') && (
        <Loader2 aria-hidden className="size-3 shrink-0 animate-spin motion-reduce:animate-none" />
      )}
      {PLACE_LABEL[place] ?? place}: {label}
    </Badge>
  )
}

/** "Sunday, September 27 · 8:00 – 10:00 PM", or both dates when it runs past midnight. */
function when(start: Date, end: Date): string {
  if (sameDay(start, new Date(end.getTime() - 1)))
    return `${longDay.format(start)} · ${timeOfDay(start.toISOString())} – ${timeOfDay(end.toISOString())}`
  return `${longDay.format(start)}, ${timeOfDay(start.toISOString())} – ${longDay.format(end)}, ${timeOfDay(end.toISOString())}`
}

type Actions = {
  canManage: boolean
  onEdit: () => void
  /** "This date" chosen for Edit: the form for this one date of a repeating event. */
  onEditDate: (occurrence: CalendarOccurrence) => void
  onDuplicate: () => void
  /** Set for somebody who holds Manage templates: opens the template editor filled in from the event. */
  onSaveAsTemplate?: () => void
  /** After a cancel, a delete, a Pick again or a place's Try again went through. */
  onChanged: () => void
  /** After a delete went through: the page reads again and offers Undo. */
  onDeleted: (id: string) => void
  onClose: () => void
}

/**
 * One event, as it opens from the calendar: when, the world, the instance, where it is published
 * and how that went (with VRChat's or Discord's own words when it failed), and, once the time
 * clicked has started, what it did (`results`). Its buttons come last.
 */
function EventBody({
  event,
  start,
  end,
  ready,
  occurrence,
  results,
  canManage = false,
  onChanged,
  children,
}: {
  event: CalendarEvent
  start: Date
  end: Date
  ready?: CalendarReady | null
  /** The date clicked, with its own change when it has one. */
  occurrence: CalendarOccurrence | null
  results?: ReactNode
  canManage?: boolean
  onChanged?: () => void
  children?: ReactNode
}) {
  // A ticked place that cannot work as things are set up, while the event can still go anywhere.
  const pending = event.state === 'draft' || event.state === 'scheduled' || event.state === 'open'
  const missing = pending ? notSetUp(event, ready) : []
  // The post waits for a channel; the event goes everywhere else as normal.
  const noChannel = pending && noChannelPicked(event, ready)
  const lines = placeLines(event, ready)
  const manage = canManage && onChanged ? onChanged : null
  const description = occurrence?.description || event.description
  const planned = occurrence ? new Date(occurrence.plannedStartsAt) : null
  const moved = planned !== null && planned.getTime() !== start.getTime()

  return (
    <div className="flex flex-col gap-3" style={{ fontSize: 'var(--text-small)' }}>
      <div className="font-mono">{when(start, end)}</div>

      {moved && (
        <div className="text-muted-foreground">
          Moved from {longDay.format(planned)}, {timeOfDay(planned.toISOString())}
        </div>
      )}

      {event.repeat !== 'none' && (
        <div className="text-muted-foreground">
          {repeatEveryText(event.repeat, event.repeatEvery ?? 1)}
          {event.repeatUntil ? `, until ${event.repeatUntil}` : ''}
          {event.repeatTimes ? `, ${event.repeatTimes} times` : ''}
        </div>
      )}

      {description && (
        <p className="line-clamp-6 whitespace-pre-wrap">
          <FillInShown text={description} />
        </p>
      )}

      <WorldLine event={event} start={start} canManage={canManage} onChanged={onChanged} />

      {event.worldListId && event.state === 'open' && isCurrent(event, start) && <NextGame eventId={event.id} />}

      {event.opening && (
        <div>
          <span className="text-muted-foreground">Instance </span>
          {event.opening.error ? (
            <span className="text-destructive">{event.opening.error}</span>
          ) : event.opening.instanceId ? (
            <button type="button" className="hover:underline" onClick={() => openInstance(event.opening!.instanceId!)}>
              {event.opening.closed ? 'Closed' : 'Open'}
            </button>
          ) : event.opening.checking ? (
            <span>Checking…</span>
          ) : (
            <span>Opening</span>
          )}
          {event.opening.joinLink && (
            <a className="ml-2 underline" href={event.opening.joinLink} target="_blank" rel="noreferrer">
              Join
            </a>
          )}
          {event.opening.firstJoinDiscordPostError && (
            <div className="text-destructive">{event.opening.firstJoinDiscordPostError}</div>
          )}
          {event.opening.firstJoinVRChatPostError && (
            <div className="text-destructive">{event.opening.firstJoinVRChatPostError}</div>
          )}
          {event.opening.firstJoinBlueskyPostError && (
            <div className="text-destructive">{event.opening.firstJoinBlueskyPostError}</div>
          )}
        </div>
      )}

      {event.invites && <InviteCounts invites={event.invites} />}

      <TwitchLines event={event} onChanged={manage} />

      {(lines.length > 0 || missing.length > 0 || noChannel || occurrence?.vrChatError || occurrence?.vrChatNote || occurrence?.googleError) && (
        <div className="flex flex-col gap-1">
          {lines.map(({ place, state, row }) => (
            <div key={place} className="flex flex-wrap items-center gap-2">
              <PlaceBadge place={place} state={state} sendAt={row?.sendAt} />
              {row?.link && state === 'published' && (
                <a className="underline" href={row.link} target="_blank" rel="noreferrer">
                  Open
                </a>
              )}
              {row?.note && (
                <span className="text-muted-foreground">
                  {state === 'skipped' && '· '}
                  {row.note}
                </span>
              )}
              {row && state === 'failed' && <PlaceProblems place={row} />}
              {row?.canTryAgain && state === 'failed' && manage && (
                <TryAgainButton send={() => calendarApi.tryAgain(event.id, place)} onDone={manage} />
              )}
            </div>
          ))}
          {missing.map((place) => (
            <div key={place} className="flex flex-wrap items-center gap-2">
              <Badge variant="destructive">{place === 'instance' || place === 'bluesky' ? DESTINATION_LABEL[place] : PLACE_LABEL[place]}</Badge>
              <NotSetUp place={place} />
            </div>
          ))}
          {noChannel && (
            <div className="flex flex-wrap items-center gap-2">
              <PlaceBadge place="channelPost" state="failed" />
              <span className="text-destructive">No channel picked</span>
            </div>
          )}
          {occurrence?.vrChatError && (
            <div className="flex flex-wrap items-center gap-2">
              <PlaceBadge place="vrchat" state="failed" />
              <span className="text-destructive">{occurrence.vrChatError}</span>
              {manage && (
                <TryAgainButton
                  send={() => calendarApi.tryAgain(event.id, 'vrchat', occurrence.plannedStartsAt)}
                  onDone={manage}
                />
              )}
            </div>
          )}
          {occurrence?.vrChatNote && (
            <div className="flex flex-wrap items-center gap-2">
              <PlaceBadge place="vrchat" state="published" />
              <span className="text-muted-foreground">{occurrence.vrChatNote}</span>
            </div>
          )}
          {occurrence?.googleError && (
            <div className="flex flex-wrap items-center gap-2">
              <PlaceBadge place="googleCalendar" state="failed" />
              <span className="text-destructive">{occurrence.googleError}</span>
              {manage && (
                <TryAgainButton
                  send={() => calendarApi.tryAgain(event.id, 'googleCalendar', occurrence.plannedStartsAt)}
                  onDone={manage}
                />
              )}
            </div>
          )}
        </div>
      )}

      {results}

      {children}
    </div>
  )
}

/** Whether `start` is the date the event is on now: the one its world was picked for. */
function isCurrent(event: CalendarEvent, start: Date): boolean {
  return event.occurrenceStartsAt !== null && Date.parse(event.occurrenceStartsAt) === start.getTime()
}

/**
 * The world, or for an event that picks from a list, the world picked for the date it is on now and
 * the list (world lists design §5). Pick again, for an editor, while that date is scheduled.
 */
function WorldLine({
  event,
  start,
  canManage,
  onChanged,
}: {
  event: CalendarEvent
  start: Date
  canManage: boolean
  onChanged?: () => void
}) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const shown = worldAt(event, start)

  if (!shown) return null

  const again = () => {
    setBusy(true)
    setError(null)
    worldPickApi
      .pickAgain(event.id)
      .then(() => onChanged?.())
      .catch((e: unknown) => setError(e instanceof ApiError ? e.message : 'Could not pick again.'))
      .finally(() => setBusy(false))
  }

  return (
    <div className="flex flex-col gap-1">
      {'worldId' in shown && (
        <div>
          <span className="text-muted-foreground">World </span>
          <WorldLink id={shown.worldId} name={shown.worldName} unnamed="id" />
        </div>
      )}
      {event.worldListId && (
        <div className="flex flex-wrap items-center gap-x-2 gap-y-1">
          <span>
            <span className="text-muted-foreground">World list </span>
            {event.worldListName}
          </span>
          {event.worldListEmpty && <span className="text-destructive">List is empty</span>}
          {canManage && event.state === 'scheduled' && isCurrent(event, start) && (
            <Button size="sm" variant="outline" disabled={busy} onClick={again}>
              Pick again
            </Button>
          )}
        </div>
      )}
      {error && <span className="text-destructive">{error}</span>}
    </div>
  )
}

/**
 * Why a place failed: the missing VRChat permission first, with where to give it, then every other
 * problem Modbot found before sending, or else VRChat's or Discord's own words.
 */
function PlaceProblems({ place }: { place: CalendarEvent['places'][number] }) {
  const problems = place.problems

  if (!problems)
    return place.missingGroupPermission ? (
      <VRChatPermissionMissing missing={place.missingGroupPermission} className="text-destructive" />
    ) : (
      place.error && <span className="text-destructive">{place.error}</span>
    )

  return (
    <div className="flex basis-full flex-col gap-0.5 text-destructive">
      {place.missingGroupPermission && <VRChatPermissionMissing missing={place.missingGroupPermission} />}
      {problems.map((p) => (
        <span key={p}>{p}</span>
      ))}
    </div>
  )
}

/**
 * "Try again" on a place that failed, or one date's VRChat change (calendar design §17.4). The
 * instance has Open now for this, so it gets no second button. Sends it again as it is. Pressed once: it stays off until the server has answered,
 * and the server refuses a second press for a place that is already being sent again.
 */
function TryAgainButton({ send, onDone }: { send: () => Promise<unknown>; onDone: () => void }) {
  const [sending, setSending] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)

  const press = () => {
    if (sending) return

    setSending(true)
    setProblem(null)

    send()
      .then(onDone)
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not try again.'))
      .finally(() => setSending(false))
  }

  return (
    <>
      <Button type="button" variant="outline" size="xs" disabled={sending} onClick={press}>
        {sending ? 'Sending…' : 'Try again'}
      </Button>
      {problem && <span className="text-destructive">{problem}</span>}
    </>
  )
}

/** "Invited N of M", and how: by VRChat invite, by Discord message, and who could not be reached. */
function InviteCounts({ invites }: { invites: CalendarInvites }) {
  const parts: [string, number][] = [
    ['VRChat invite', invites.vrChat],
    ['Discord message', invites.discord],
    ["Couldn't reach", invites.couldNotReach],
    ['No way to reach', invites.noWay],
    ["Didn't ask for invites", invites.notAsked ?? 0],
  ]

  return (
    <div>
      <span className="text-muted-foreground">Invites </span>
      <span>
        Invited {invites.invited} of {invites.total}
      </span>
      <div className="flex flex-wrap gap-x-3 text-muted-foreground">
        {parts
          .filter(([, count]) => count > 0)
          .map(([label, count]) => (
            <span key={label}>
              {label} <span className="font-mono text-foreground">{count}</span>
            </span>
          ))}
      </div>
    </div>
  )
}

/** Opens the instance for the event's current or next time, once. */
function OpenNowButton({ event, onChanged }: { event: CalendarEvent; onChanged: () => void }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const open = () => {
    setBusy(true)
    setError(null)
    calendarApi
      .openNow(event.id)
      .then(onChanged)
      .catch((e: unknown) => setError(e instanceof ApiError ? e.message : 'Could not open the instance.'))
      .finally(() => setBusy(false))
  }

  return (
    <>
      <Button size="sm" variant="outline" disabled={busy} onClick={open}>
        Open now
      </Button>
      {error && <span className="basis-full text-destructive">{error}</span>}
    </>
  )
}

/** Brings a cancelled date of a repeating event back. */
function BringBackButton({
  event,
  plannedStartsAt,
  onChanged,
}: {
  event: CalendarEvent
  plannedStartsAt: string
  onChanged: () => void
}) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const bringBack = () => {
    setBusy(true)
    setError(null)
    calendarApi
      .bringBackDate(event.id, plannedStartsAt)
      .then(onChanged)
      .catch((e: unknown) => setError(e instanceof ApiError ? e.message : 'Could not bring the date back.'))
      .finally(() => setBusy(false))
  }

  return (
    <>
      <Button size="sm" disabled={busy} onClick={bringBack}>
        Bring back
      </Button>
      {error && <span className="basis-full text-destructive">{error}</span>}
    </>
  )
}

/** Edit, Open now, Duplicate, Cancel event and Delete, for somebody who may change the event. */
function EventButtons({
  event,
  now,
  shown,
  plannedStartsAt,
  onEdit,
  onDuplicate,
  onSaveAsTemplate,
  onChanged,
  onAsk,
}: Pick<Actions, 'onEdit' | 'onDuplicate' | 'onSaveAsTemplate' | 'onChanged'> & {
  event: CalendarEvent
  now: Date
  shown: DetailButtons
  /** The clicked date, as the repeat plans it; null when the click was on no date. */
  plannedStartsAt: string | null
  onAsk: (what: 'cancel' | 'delete') => void
}) {
  return (
    <>
      {shown.edit && (
        <Button size="sm" onClick={onEdit}>
          Edit
        </Button>
      )}
      {shown.bringBack && plannedStartsAt && (
        <BringBackButton event={event} plannedStartsAt={plannedStartsAt} onChanged={onChanged} />
      )}
      {canOpenNow(event, now) && <OpenNowButton event={event} onChanged={onChanged} />}
      <Button size="sm" variant="outline" onClick={onDuplicate}>
        Duplicate
      </Button>
      {onSaveAsTemplate && (
        <Button size="sm" variant="outline" onClick={onSaveAsTemplate}>
          Save as template
        </Button>
      )}
      {shown.cancelEvent && (
        <Button size="sm" variant="outline" onClick={() => onAsk('cancel')}>
          Cancel event
        </Button>
      )}
      <Button size="sm" variant="destructive" onClick={() => onAsk('delete')}>
        Delete
      </Button>
    </>
  )
}

/**
 * The cancel's confirmation. With a channel on the event it offers to post in that channel that the
 * event is cancelled, ticked when the event has a channel post (calendar design §14.4): an edit to
 * the old card notifies nobody. Closes only once the server has said yes, like `ConfirmDialog`.
 */
function CancelBody({ event, onClose, onDone }: { event: CalendarEvent; onClose: () => void; onDone: () => void }) {
  const channel = !!event.channelId
  const [post, setPost] = useState(channel && event.postToChannel)
  const [sending, setSending] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)

  const send = () => {
    setSending(true)
    setProblem(null)

    calendarApi
      .cancel(event.id, channel && post)
      .then(() => {
        onClose()
        onDone()
      })
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not cancel the event.'))
      .finally(() => setSending(false))
  }

  return (
    <DialogContent
      title={`Cancel “${titleOf(event.title)}”?`}
      className="max-w-[460px]"
      foot={
        <DialogFoot>
          <Button size="sm" variant="outline" onClick={onClose} disabled={sending}>
            Cancel
          </Button>
          <Button size="sm" variant="destructive" onClick={send} disabled={sending}>
            {sending ? 'Sending…' : 'Cancel event'}
          </Button>
        </DialogFoot>
      }
    >
      {channel || problem ? (
        <div className="flex flex-col gap-3">
          {channel && (
            <Checkbox checked={post} onChange={setPost}>
              Post that it&apos;s cancelled in the channel
            </Checkbox>
          )}
          {problem && <Outcome tone="problem">{problem}</Outcome>}
        </div>
      ) : null}
    </DialogContent>
  )
}

function Heading({
  event,
  title,
  dateCancelled,
  children,
}: {
  event: CalendarEvent
  title: string
  dateCancelled: boolean
  children?: ReactNode
}) {
  return (
    <div className="flex items-start gap-2">
      <div className="flex min-w-0 flex-1 flex-col gap-1">
        <div className="font-label [overflow-wrap:anywhere]" style={{ fontSize: 'calc(var(--text-base) + 1px)' }}>
          {title}
        </div>
        <div>
          <StateBadge event={event} dateCancelled={dateCancelled} />
        </div>
      </div>
      {children}
    </div>
  )
}

/**
 * The event, next to where it was clicked, the way Google opens one. Without a spot to point at (a
 * link to `?event=`), it opens as a dialog in the middle instead.
 *
 * On a phone it rises from the bottom as a sheet with its buttons pinned under it, wherever it was
 * tapped: a popover 22rem wide has no room on either side of a tap there, and Radix can flip it to
 * the other side but not slide it along, so it hung off the left edge (mobile review 2026-09-28, #2).
 */
export function EventDetails({
  event,
  start,
  end,
  spot,
  results,
  live,
  ready,
  now,
  ...actions
}: Actions & {
  event: CalendarEvent
  start: Date
  end: Date
  spot: Spot | null
  /** Show what this time did: it has started, and the account may see analytics. */
  results: boolean
  live: number
  /** Which places are set up, from the calendar's own read. */
  ready?: CalendarReady | null
  /** The page's clock: a date still to come can be changed on its own, and Open now is offered by it. */
  now: Date
}) {
  const [confirm, setConfirm] = useState<'cancel' | 'delete' | null>(null)
  const [choosing, setChoosing] = useState<'edit' | 'cancel' | 'delete' | null>(null)
  const sheet = useMedia(SHEET)

  // While anything is being sent, the event is read again every few seconds (calendar design
  // §17.3). Not every step writes to the live stream -- an edit reaching a place that already had
  // the event writes nothing -- so without this "Sending…" could outlast the sending.
  const opening = event.opening
  const sending =
    anySending(placeLines(event, ready)) || (!!opening && !opening.error && !opening.instanceId && !opening.instanceMade)
  const reread = useRef(actions.onChanged)

  useEffect(() => {
    reread.current = actions.onChanged
  })

  useEffect(() => {
    if (!sending) return

    const timer = window.setInterval(() => reread.current(), LOOK_AGAIN_MS)
    return () => window.clearInterval(timer)
  }, [sending])

  // The date clicked. A repeating event's Edit asks "This date" or "All dates" while that date is
  // still to come, and so do Cancel and Delete unless the date was cancelled on its own (calendar
  // design §2.2). A cancelled date has Bring back instead of Cancel event.
  const found = dateAt(event, start)
  const occurrence = found?.occurrence ?? null
  const dateCancelled = found?.cancelled ?? false
  const title = titleOf(occurrence?.title || event.title)
  const allowed = detailButtons({
    repeat: event.repeat,
    state: event.state,
    hasDate: occurrence !== null,
    dateCancelled,
    future: end.getTime() > now.getTime(),
  })

  const buttons = actions.canManage ? (
    <EventButtons
      event={event}
      now={now}
      shown={allowed}
      plannedStartsAt={occurrence?.plannedStartsAt ?? null}
      onEdit={() => (allowed.editAsks ? setChoosing('edit') : actions.onEdit())}
      onDuplicate={actions.onDuplicate}
      onSaveAsTemplate={actions.onSaveAsTemplate}
      onChanged={actions.onChanged}
      onAsk={(what) => {
        if (what === 'cancel' && allowed.cancelAsks) setChoosing('cancel')
        else if (what === 'delete' && allowed.deleteAsks) setChoosing('delete')
        else setConfirm(what)
      }}
    />
  ) : (
    actions.onSaveAsTemplate && (
      <Button size="sm" variant="outline" onClick={actions.onSaveAsTemplate}>
        Save as template
      </Button>
    )
  )
  const shown = results ? <EventResults event={event} start={start} live={live} /> : undefined
  const body = (
    <EventBody
      event={event}
      start={start}
      end={end}
      ready={ready}
      occurrence={occurrence}
      results={shown}
      canManage={actions.canManage}
      onChanged={actions.onChanged}
    >
      {buttons && <div className="flex flex-wrap gap-2 pt-1">{buttons}</div>}
    </EventBody>
  )

  const done = () => {
    actions.onChanged()
    actions.onClose()
  }

  // A deleted event is read again and offered back, by the page.
  const deleted = () => {
    actions.onDeleted(event.id)
    actions.onClose()
  }

  // Beside the popover rather than inside it, so the confirmation is not taken for a click outside
  // the popover that closes both.
  const confirmation = (
    <>
      <ConfirmDialog
        open={confirm === 'delete'}
        onOpenChange={(open) => !open && setConfirm(null)}
        title={`Delete “${titleOf(event.title)}”?`}
        subtitle={deleteWords(event.repeat) ?? undefined}
        action="Delete"
        failed="Could not delete the event."
        onConfirm={() => calendarApi.remove(event.id)}
        onDone={deleted}
      />
      <Dialog open={confirm === 'cancel'} onOpenChange={(open) => !open && setConfirm(null)}>
        {confirm === 'cancel' && <CancelBody event={event} onClose={() => setConfirm(null)} onDone={done} />}
      </Dialog>
      {choosing && occurrence && (
        <DatesDialog
          title={`${choosing === 'cancel' ? 'Cancel' : choosing === 'delete' ? 'Delete' : 'Edit'} “${title}”?`}
          when={when(start, end)}
          words={choosing === 'delete' ? DELETE_CHOICE_WORDS : null}
          destructive={choosing !== 'edit'}
          failed={
            choosing === 'cancel'
              ? 'Could not cancel the event.'
              : choosing === 'delete'
                ? 'Could not delete the event.'
                : 'Could not open the event.'
          }
          channelTick={choosing === 'cancel' && !!event.channelId ? event.postToChannel : null}
          onClose={() => setChoosing(null)}
          onThisDate={(post) => {
            if (choosing === 'edit') {
              // A cancelled date is brought back first: the form changes a date that happens.
              if (!dateCancelled) {
                actions.onEditDate(occurrence)
                return null
              }

              return calendarApi.bringBackDate(event.id, occurrence.plannedStartsAt).then(() => {
                actions.onChanged()
                actions.onEditDate(occurrence)
              })
            }
            return calendarApi.cancelDate(event.id, occurrence.plannedStartsAt, post).then(done)
          }}
          onAllDates={(post) => {
            if (choosing === 'edit') {
              actions.onEdit()
              return null
            }
            if (choosing === 'delete') return calendarApi.remove(event.id).then(deleted)
            return calendarApi.cancel(event.id, post).then(done)
          }}
        />
      )}
    </>
  )

  if (sheet)
    return (
      <>
        <Dialog open onOpenChange={(open) => !open && actions.onClose()}>
          <DialogContent
            title={title}
            subtitle={<StateBadge event={event} dateCancelled={dateCancelled} />}
            foot={buttons && <DialogFoot>{buttons}</DialogFoot>}
          >
            <EventBody
              event={event}
              start={start}
              end={end}
              ready={ready}
              occurrence={occurrence}
              results={shown}
              canManage={actions.canManage}
              onChanged={actions.onChanged}
            />
          </DialogContent>
        </Dialog>
        {confirmation}
      </>
    )

  if (!spot)
    return (
      <>
        <Dialog open onOpenChange={(open) => !open && actions.onClose()}>
          <DialogContent
            title={title}
            subtitle={<StateBadge event={event} dateCancelled={dateCancelled} />}
            className="max-w-[560px]"
          >
            {body}
          </DialogContent>
        </Dialog>
        {confirmation}
      </>
    )

  const holdOpen = (e: Event) => {
    if (confirm !== null || choosing !== null) e.preventDefault()
  }

  return (
    <>
      <Popover.Root open onOpenChange={(open) => !open && actions.onClose()}>
        <Popover.Anchor asChild>
          <div aria-hidden className="pointer-events-none fixed" style={spot} />
        </Popover.Anchor>
        <PopoverPortal>
          <Popover.Content
            side="right"
            align="start"
            sideOffset={8}
            collisionPadding={8}
            aria-label={title}
            onInteractOutside={holdOpen}
            onEscapeKeyDown={holdOpen}
            className="z-40 flex max-h-[var(--radix-popover-content-available-height)] w-[22rem] max-w-[calc(100vw-1rem)] flex-col gap-3 overflow-y-auto rounded-sm border-(length:--hairline) bg-popover p-(--panel-pad) text-popover-foreground shadow-sm outline-none"
          >
            <Heading event={event} title={title} dateCancelled={dateCancelled}>
              <Popover.Close
                aria-label="Close"
                className="grid shrink-0 place-items-center rounded-sm text-muted-foreground hover:bg-muted hover:text-foreground"
                style={{ height: 'var(--control-h)', width: 'var(--control-h)' }}
              >
                <X className="size-4" />
              </Popover.Close>
            </Heading>
            {body}
          </Popover.Content>
        </PopoverPortal>
      </Popover.Root>
      {confirmation}
    </>
  )
}

/**
 * "This date" or "All dates", for Edit and Cancel on a repeating event. For a cancel, either button
 * is the confirmation itself; it stays open with the server's words when the cancel fails. A cancel
 * of an event with a channel offers the same tick as the one-off cancel (`CancelBody`), for either
 * choice (calendar design §14.4).
 */
function DatesDialog({
  title,
  when,
  words,
  destructive,
  failed,
  channelTick,
  onClose,
  onThisDate,
  onAllDates,
}: {
  title: string
  when: string
  /** What each answer does, for a delete; null for the others. */
  words: string | null
  destructive: boolean
  failed: string
  /** Where the channel-post tick starts, or null to show none. */
  channelTick: boolean | null
  onClose: () => void
  /** A request to wait for, or null when the choice only opens something. `post`: the tick. */
  onThisDate: (post: boolean) => Promise<unknown> | null
  onAllDates: (post: boolean) => Promise<unknown> | null
}) {
  const [sending, setSending] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const [post, setPost] = useState(channelTick ?? false)

  const choose = (pick: (post: boolean) => Promise<unknown> | null) => {
    const request = pick(channelTick !== null && post)
    if (!request) {
      onClose()
      return
    }

    setSending(true)
    setProblem(null)
    request
      .then(onClose)
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : failed))
      .finally(() => setSending(false))
  }

  return (
    <Dialog open onOpenChange={(open) => !open && !sending && onClose()}>
      <DialogContent
        title={title}
        subtitle={<span className="font-mono">{when}</span>}
        className="max-w-[460px]"
        foot={
          <DialogFoot>
            <Button size="sm" variant="outline" disabled={sending} onClick={() => choose(onThisDate)}>
              This date
            </Button>
            <Button size="sm" variant={destructive ? 'destructive' : 'default'} disabled={sending} onClick={() => choose(onAllDates)}>
              All dates
            </Button>
          </DialogFoot>
        }
      >
        {words || channelTick !== null || problem ? (
          <div className="flex flex-col gap-3">
            {words && <p>{words}</p>}
            {channelTick !== null && (
              <Checkbox checked={post} onChange={setPost}>
                Post that it&apos;s cancelled in the channel
              </Checkbox>
            )}
            {problem && <Outcome tone="problem">{problem}</Outcome>}
          </div>
        ) : null}
      </DialogContent>
    </Dialog>
  )
}
