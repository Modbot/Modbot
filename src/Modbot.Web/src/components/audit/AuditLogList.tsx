import { Fragment, useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { ChevronRight } from 'lucide-react'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardFooter, CardHeader } from '@/components/ui/card'
import { EmptyRow } from '@/components/PanelGrid'
import { NarrowRow, NarrowRows, Table, Td, Th, Tr } from '@/components/ui/data-table'
import { EntryDetail } from '@/components/audit/EntryDetail'
import { groupRuns, groupSources, mergeSameFacts, rowClip, rowSources, type FactGroup, type FactRow } from '@/lib/factRows'
import { FilterBar } from '@/components/filters/FilterBar'
import { FactSentence } from '@/components/factSentence'
import { FactTime, SourceBadge } from '@/components/facts'
import { formatDay, sourceLabel } from '@/lib/format'
import { chipFor, isFiltered, type FilterChip, type FilterOption, type FilterProperty } from '@/lib/filters'
import { useListSelection } from '@/lib/listSelection'
import { auditMatches } from '@/lib/liveRules'
import type { LiveEvent } from '@/lib/liveStream'
import { auditQueryFrom } from '@/lib/pageFilters'
import { api, ApiError, type AuditCause, type AuditEntry, type AuditFilters, type AuditPage } from '@/lib/api'
import { causeWords, rowCauses, ruleOptions, withCause } from '@/lib/auditCauses'
import { useShortcuts } from '@/lib/shortcuts'
import { openAccount, openDiscordPerson, openInstance, openPerson } from '@/lib/subject'
import { useLiveStream } from '@/lib/useLiveStream'
import { cn } from '@/lib/utils'
import { Empty } from '@/components/ListParts'

/** A burst of facts -- a sweep, six clients reporting one join -- is one read, not one each. */
const SETTLE_MS = 400

/** Scrolled less than this is "at the top": new rows go straight in. Further down, they wait behind a count. */
const AT_TOP_PX = 40

/**
 * What actually scrolls this list. The app scrolls inside its own `<main>`, or a popup inside its
 * own tab, not the window, so `window.scrollY` stays 0 however far down the reader is -- and read
 * that way, every new row went straight in under them and pushed what they were reading down the
 * screen.
 */
function scrollerOf(el: HTMLElement | null): HTMLElement {
  for (let node = el?.parentElement ?? null; node; node = node.parentElement) {
    const { overflowY } = getComputedStyle(node)
    if ((overflowY === 'auto' || overflowY === 'scroll') && node.scrollHeight > node.clientHeight) return node
  }
  return (document.scrollingElement as HTMLElement | null) ?? document.documentElement
}

/**
 * Newest first by when it happened, as the server orders it. New facts are merged in by that
 * order, not stacked on top by arrival: a client that sends its backlog late delivers facts
 * that happened an hour ago, and stacking them put 6:40 PM above 7:04 PM.
 */
const newestFirst = (a: AuditEntry, b: AuditEntry) =>
  b.occurredAt.localeCompare(a.occurredAt) || b.id - a.id

// `Import` is a legacy source: imports file each record under where it really came from now, and
// nothing writes it any more. It stays on the list, and in the defaults, so the rows that do hold
// it are still findable (import design §5.1).
const SOURCES = ['AuditLog', 'SyncDiff', 'Companion', 'Discord', 'Manual', 'Modbot', 'Import']

const NONE: FilterChip[] = []

/**
 * The Show filter's choices. "Everything" narrows nothing, and is a choice so the chip can sit in
 * the bar from the start and say what the list is showing.
 */
const SHOWS: FilterOption[] = [
  { value: 'everything', label: 'Everything' },
  { value: 'moderation', label: 'Moderation only' },
  { value: 'presence', label: 'Presence' },
  { value: 'discord', label: 'Discord' },
]

/**
 * The merged timeline (spec 5.9.5): the filter bar and the rows under it.
 *
 * One log, because the questions people actually ask span sources: *"who changed the ban
 * threshold just before these bans?"* is unanswerable in either log alone. The default chips show
 * VRChat, Discord and Client and leave Sync out -- a sweep's noticed changes have a time window
 * and no actor, and they crowd the exact entries when both are on. One click on the chip brings
 * them back.
 *
 * The same list on the Audit log page and inside an instance's popup, so a change to how the log
 * reads shows in both. The page keeps its chips in the address; a popup keeps them in state and
 * pins the ones that name what it is about (`fixed`), which are applied to every read and never
 * drawn as chips, because taking one off would leave the popup showing somebody else's evening.
 *
 * The filters offered here come from the server and are already narrowed to what this account may
 * read. That is a convenience, not the enforcement — the server filters every query regardless,
 * so a hand-edited request gains nothing.
 */
export function AuditLogList({
  chips,
  starts,
  onChange,
  fixed = NONE,
  factId = null,
  openAt = null,
  place,
  showFilter = false,
  concerns,
  foundUnder,
}: {
  chips: FilterChip[]
  /** Where the list starts: the first is what Clear puts back, and "filtered" means not at any of them. */
  starts: FilterChip[][]
  onChange: (chips: FilterChip[]) => void
  /** Chips applied to every read and kept out of the bar: what a popup's list is about. */
  fixed?: FilterChip[]
  /** The entry the address names, whose row is marked and opened. */
  factId?: string | null
  /** That entry, once read: the list starts a minute past it. */
  openAt?: AuditEntry | null
  /** A card of its own on the page; run to the edges of the section that holds it in a popup. */
  place: 'page' | 'popup'
  /** Offer the Show filter: Everything, Moderation only, Presence or Discord. A person's list does. */
  showFilter?: boolean
  /**
   * Whether a live event is about what the list is pinned to, where the pinned chips cannot say it
   * themselves: a person chip names one account, and the server reads every account tied to it.
   */
  concerns?: (event: LiveEvent) => boolean
  /** Which of a person's accounts a row was found under, beside its sources (one view per person design §4). */
  foundUnder?: (entry: AuditEntry) => string | undefined
}) {
  const [filters, setFilters] = useState<AuditFilters | null>(null)
  const [pages, setPages] = useState<AuditPage[]>([])
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)
  // Bumped by a failed read's "Try again", which reads the first page again with the same filters.
  const [tries, setTries] = useState(0)

  // New facts waiting above the top row while the list is scrolled (see below).
  const [pending, setPending] = useState(0)

  // The pinned chips first, so a chip for the same property among the changeable ones never wins.
  const all = useMemo(() => [...fixed, ...chips], [fixed, chips])

  const query = useMemo(() => {
    const from = auditQueryFrom(all)
    return {
      ...from,
      // Opened at one entry: a minute past it, so the entry is near the top rather than a page
      // down, and the row is brought into view (see Row). A minute and not a second, because the
      // entry may be the second fact of a decision whose row is VRChat's record of it, which lands
      // seconds after Modbot's own. A day picked in the filter still wins.
      to: from.to ?? (openAt ? new Date(Date.parse(openAt.occurredAt) + 60_000).toISOString() : undefined),
      limit: 50,
    }
  }, [all, openAt])

  useEffect(() => {
    api.auditFilters().then(setFilters).catch(() => setFilters(null))
  }, [])

  useEffect(() => {
    let cancelled = false

    // The previous page stays on screen until the new one lands. Blanking it first would flash an
    // empty table between every keystroke in the id filters, and an empty audit log is a sentence
    // nobody should read by accident.
    api
      .audit(query)
      .then((page) => {
        if (cancelled) return
        setPages([page])
        setError(null)
        // What was counted as new was counted against the filters before these.
        setPending(0)
      })
      .catch((e: unknown) => {
        if (cancelled) return
        setError(
          e instanceof ApiError && e.status === 403
            ? 'You do not have permission to read either log.'
            : 'Could not load the audit log.',
        )
      })
      .finally(() => {
        if (!cancelled) setLoading(false)
      })

    return () => {
      cancelled = true
    }
  }, [query, tries])

  const more = useCallback(() => {
    const last = pages[pages.length - 1]
    if (!last?.next) return

    setLoading(true)
    api
      .audit({ ...query, before: last.next })
      .then((page) => setPages((p) => [...p, page]))
      .catch(() => setError('Could not load more.'))
      .finally(() => setLoading(false))
  }, [pages, query])

  const entries = useMemo(() => pages.flatMap((p) => p.entries), [pages])
  // One thing two sources both recorded is one row with both badges (lib/factRows). Merged after
  // the pages are joined, so a pair split across "Load more" comes together once both are loaded.
  const rows = useMemo(() => mergeSameFacts(entries), [entries])
  // Rows next to each other that are the same kind of thing about the same person in the same
  // minute are one group, drawn as one row that opens to them. Grouped after the pages are joined
  // for the same reason: a group cut in two by "Load more" joins up once the rest is loaded.
  const groups = useMemo(() => groupRuns(rows), [rows])
  const coverage = pages[0]?.coverage
  const next = pages[pages.length - 1]?.next

  // New facts, as they land. A fact that belongs on this list -- it passes the same filters --
  // is read back from the server and put above the top row, so what appears is exactly the entry
  // the log would show, never a guess at it from the event. With the list scrolled, rows arriving
  // under the reader would move what they are looking at, so they wait behind a count instead.
  const settle = useRef<number | undefined>(undefined)
  const listRef = useRef<HTMLDivElement>(null)

  const prepend = useCallback(() => {
    api
      .audit(query)
      .then((page) => {
        setPages((current) => {
          const first = current[0]
          if (!first) return [page]

          const known = new Set(first.entries.map((entry) => entry.id))
          const fresh = page.entries.filter((entry) => !known.has(entry.id))
          if (fresh.length === 0) return current
          const merged = [...fresh, ...first.entries].sort(newestFirst)
          return [{ ...first, entries: merged, coverage: page.coverage }, ...current.slice(1)]
        })
        setPending(0)
      })
      .catch(() => undefined)
  }, [query])

  // The Show chip is a set of types the server keeps, sent with the filter list. Until that list has
  // arrived nothing can be ruled out, and the read that follows filters exactly anyway.
  const shown = useMemo(() => {
    const show = query.show
    if (!show || !filters) return null
    return new Set(filters.types.filter((t) => t.shows.includes(show)).map((t) => t.value))
  }, [query.show, filters])

  // A live event does not say what caused it, so while a cause filter is on the server decides:
  // the count is what a read back shows above the top row that the list does not hold yet.
  const topIds = useRef<Set<number>>(new Set())
  useEffect(() => {
    topIds.current = new Set(pages[0]?.entries.map((entry) => entry.id))
  }, [pages])
  const countNew = useCallback(() => {
    api
      .audit(query)
      .then((page) => setPending(page.entries.filter((entry) => !topIds.current.has(entry.id)).length))
      .catch(() => undefined)
  }, [query])
  const causeFiltered = Boolean(query.causedBy?.length || query.rule?.length)

  useLiveStream(
    useCallback(
      (event: LiveEvent) => {
        if (!auditMatches(event, query)) return
        if (concerns && !concerns(event)) return
        if (shown && !shown.has(event.type)) return

        if (scrollerOf(listRef.current).scrollTop > AT_TOP_PX) {
          if (causeFiltered) {
            window.clearTimeout(settle.current)
            settle.current = window.setTimeout(countNew, SETTLE_MS)
          } else setPending((n) => n + 1)
          return
        }

        window.clearTimeout(settle.current)
        settle.current = window.setTimeout(prepend, SETTLE_MS)
      },
      [query, prepend, concerns, shown, causeFiltered, countNew],
    ),
  )

  useEffect(() => () => window.clearTimeout(settle.current), [])

  const showNew = () => {
    scrollerOf(listRef.current).scrollTo({ top: 0 })
    prepend()
  }

  // Rows open on click into everything the entry holds. The entry the address names opens too,
  // because whoever followed that link came for that one.
  //
  // A group is open when any entry inside it is marked open, so it stays open when newer entries
  // join it at the top or older ones at the bottom. Its events open on their own, one by one.
  const [expanded, setExpanded] = useState<Set<number>>(() => new Set())
  const [expandedEvents, setExpandedEvents] = useState<Set<number>>(() => new Set())
  const idsOf = (group: FactGroup) => group.rows.flatMap((row) => [row.entry, ...row.also].map((seen) => seen.id))
  const isOpen = (group: FactGroup) =>
    group.rows.some((row) => isNamed(row, factId)) || idsOf(group).some((id) => expanded.has(id))
  const toggle = (group: FactGroup) =>
    setExpanded((current) => {
      const next = new Set(current)
      if (isOpen(group)) idsOf(group).forEach((id) => next.delete(id))
      else next.add(group.rows[0].entry.id)
      return next
    })
  const isEventOpen = (row: FactRow) => expandedEvents.has(row.entry.id) || isNamed(row, factId)
  const toggleEvent = (row: FactRow) =>
    setExpandedEvents((current) => {
      const next = new Set(current)
      if (isEventOpen(row)) next.delete(row.entry.id)
      else next.add(row.entry.id)
      return next
    })

  // `j`/`k` move down and up the rows; `Enter` opens the selected row; `o` opens what it is about.
  // Page keys, so inside a popup they wait like the page's own.
  const { rowProps, selected } = useListSelection(
    groups.length,
    (i) => {
      const group = groups[i]
      if (group) toggle(group)
    },
    place,
  )

  useShortcuts(place === 'popup' ? [] : [
    {
      keys: 'o',
      label: 'Open the person, account or instance the selected row is about',
      group: 'Lists',
      page: true,
      keyboardOnly: true,
      run: () => {
        const entry = selected === null ? undefined : groups[selected]?.rows[0].entry
        if (!entry) return
        if (entry.subjectKind === 'Person')
          (entry.subjectPlatform.toLowerCase() === 'discord' ? openDiscordPerson : openPerson)(entry.subjectId)
        else if (entry.subjectKind === 'Account') openAccount(entry.subjectId)
        else if (entry.subjectKind === 'Instance' && entry.modbotInstanceId) openInstance(entry.modbotInstanceId)
      },
    },
    ...(pending > 0 ? [{ label: `${pending} new`, group: 'Page' as const, page: true, run: showNew }] : []),
  ])

  // Names for the ids the About and World chips hold: the ones picked from a search, and the ones
  // the rows on screen already carry, so a chip read back from the address shows a name as well.
  const [picked, setPicked] = useState<Record<string, string>>({})
  const remember = useCallback(
    (option: FilterOption) => setPicked((current) => ({ ...current, [option.value]: option.label })),
    [],
  )
  const names = useMemo(() => {
    const people = new Map<string, string>()
    const worlds = new Map<string, string>()
    for (const entry of entries) {
      if (entry.subjectName && entry.subjectKind === 'Person') people.set(entry.subjectId, entry.subjectName)
      if (entry.worldId && entry.worldName) worlds.set(entry.worldId, entry.worldName)
    }
    for (const [id, name] of Object.entries(picked)) {
      people.set(id, name)
      worlds.set(id, name)
    }
    const known = (map: Map<string, string>, chip: string) =>
      chips
        .filter((c) => c.property === chip)
        .flatMap((c) => c.values)
        .filter((id) => map.has(id))
        .map((id) => ({ value: id, label: map.get(id)! }))
    return { people: known(people, 'subject'), worlds: known(worlds, 'world') }
  }, [entries, picked, chips])

  // A click on a row's cause narrows the list to that feature and rule, keeping the other filters.
  const setCause = useCallback((cause: AuditCause) => onChange(withCause(chips, cause)), [chips, onChange])

  // The Rule filter is offered once a feature is picked, or when a rule is already chosen.
  const rules = useMemo(
    () => (chipFor(all, 'causedBy') || chipFor(all, 'rule') ? ruleOptions(filters?.causes ?? [], entries, all) : null),
    [filters, entries, all],
  )

  const properties = useMemo<FilterProperty[]>(
    () =>
      (
        [
          ...(showFilter
            ? [{ id: 'show', label: 'Show', kind: 'choice', multi: false, negatable: false, options: SHOWS } satisfies FilterProperty]
            : []),
          { id: 'source', label: 'Source', kind: 'choice', options: SOURCES.map((s) => ({ value: s, label: sourceLabel(s) })) },
          {
            id: 'type',
            label: 'Type',
            kind: 'choice',
            options: (filters?.types ?? []).map((t) => ({ value: t.value, label: t.label })),
            placeholder: 'Type',
          },
          {
            id: 'category',
            label: 'Log',
            kind: 'choice',
            multi: false,
            negatable: false,
            options: [
              ...(filters?.canViewModeration !== false ? [{ value: 'Moderation', label: 'Moderation' }] : []),
              ...(filters?.canViewOperational !== false ? [{ value: 'Operational', label: 'Operational' }] : []),
            ],
          },
          {
            id: 'actor',
            label: 'Done by',
            kind: 'choice',
            multi: false,
            negatable: false,
            freeText: true,
            options: (filters?.actors ?? []).map((a) => ({ value: a.id, label: a.name ?? a.id, count: a.actions })),
            placeholder: 'Name or id',
          },
          ...(filters?.causes.length || chipFor(all, 'causedBy')
            ? [
                {
                  id: 'causedBy',
                  label: 'Caused by',
                  kind: 'choice',
                  options: (filters?.causes ?? []).map((c) => ({ value: c.feature, label: c.label })),
                } satisfies FilterProperty,
              ]
            : []),
          ...(rules
            ? [{ id: 'rule', label: 'Rule', kind: 'choice', negatable: false, options: rules } satisfies FilterProperty]
            : []),
          {
            id: 'subject',
            label: 'About',
            kind: 'search',
            placeholder: 'Name or id',
            options: names.people,
            search: searchPeople,
            onPick: remember,
          },
          {
            id: 'world',
            label: 'World',
            kind: 'search',
            placeholder: 'Name or id',
            options: names.worlds,
            search: searchWorlds,
            onPick: remember,
          },
          { id: 'instance', label: 'Instance number', kind: 'id', placeholder: '39047' },
          { id: 'when', label: 'When', kind: 'date' },
          {
            id: 'precision',
            label: 'Time',
            kind: 'choice',
            multi: false,
            negatable: false,
            options: [
              { value: 'Exact', label: 'Exact' },
              { value: 'Window', label: 'A window' },
            ],
          },
          { id: 'hasActor', label: 'Somebody named', kind: 'yesno' },
          { id: 'text', label: 'Text', kind: 'text', placeholder: 'A word or phrase' },
        ] satisfies FilterProperty[]
      )
        // A pinned property is not on offer: a second chip for it could only disagree with the pin.
        .filter((p) => !fixed.some((c) => c.property === p.id)),
    [filters, names, remember, fixed, showFilter, rules, all],
  )

  if (error) {
    const tryAgain = () => {
      setError(null)
      setTries((n) => n + 1)
    }
    return place === 'page' ? (
      <Empty tone="danger" onTryAgain={tryAgain}>{error}</Empty>
    ) : (
      <EmptyRow tone="danger" onTryAgain={tryAgain}>{error}</EmptyRow>
    )
  }

  // Nothing has been read yet. Later reads keep the list on screen until they land (see above).
  if (pages.length === 0) return place === 'page' ? <Empty tone="loading" /> : <EmptyRow tone="loading" />

  const bar = (
    <FilterBar properties={properties} chips={chips} starts={starts} onChange={onChange} place={place}>
      {pending > 0 && (
        <Button size="sm" variant="outline" onClick={showNew}>
          {pending} new
        </Button>
      )}
    </FilterBar>
  )

  const list = (
    <>
      {entries.length === 0 && !loading ? (
        <EmptyRow>No entries match these filters.</EmptyRow>
      ) : (
        <Table
          nameColumn={3}
          narrow={
            <NarrowRows>
              {groups.map((group) => {
                const [first] = group.rows
                const grouped = group.rows.length > 1
                const open = isOpen(group)
                return (
                  <Fragment key={group.id}>
                    <NarrowFact
                      row={first}
                      sources={groupSources(group)}
                      count={grouped ? group.rows.length : undefined}
                      from={foundUnder?.(first.entry)}
                      marked={!grouped && isNamed(first, factId)}
                      open={open}
                      onToggle={() => toggle(group)}
                      onCause={setCause}
                    />
                    {grouped &&
                      open &&
                      group.rows.map((row) => (
                        <NarrowFact
                          key={row.entry.id}
                          nested
                          row={row}
                          sources={rowSources(row)}
                          from={foundUnder?.(row.entry)}
                          marked={isNamed(row, factId)}
                          open={isEventOpen(row)}
                          onToggle={() => toggleEvent(row)}
                          onCause={setCause}
                        />
                      ))}
                  </Fragment>
                )
              })}
            </NarrowRows>
          }
          head={
            <>
              <Th className="w-0 pr-0" />
              <Th>When</Th>
              <Th>Source</Th>
              <Th>What happened</Th>
            </>
          }
        >
          {groups.map((group, i) => {
            const [first] = group.rows
            const grouped = group.rows.length > 1
            const open = isOpen(group)
            return (
              <Fragment key={group.id}>
                <Row
                  row={first}
                  sources={groupSources(group)}
                  count={grouped ? group.rows.length : undefined}
                  from={foundUnder?.(first.entry)}
                  marked={!grouped && isNamed(first, factId)}
                  open={open}
                  onToggle={() => toggle(group)}
                  onCause={setCause}
                  {...rowProps(i)}
                />
                {grouped &&
                  open &&
                  group.rows.map((row) => (
                    <Row
                      key={row.entry.id}
                      nested
                      row={row}
                      sources={rowSources(row)}
                      from={foundUnder?.(row.entry)}
                      marked={isNamed(row, factId)}
                      open={isEventOpen(row)}
                      onToggle={() => toggleEvent(row)}
                      onCause={setCause}
                    />
                  ))}
              </Fragment>
            )
          })}
        </Table>
      )}

      <CardFooter className="gap-3 text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
        <span>
          <span className="font-mono">{rows.length}</span> {rows.length === 1 ? 'entry' : 'entries'} shown
          {isFiltered(chips, starts) && ' · filtered'}
        </span>
        <span className="flex-1" />
        {next && (
          <Button size="xs" variant="outline" disabled={loading} onClick={more}>
            {loading ? 'Loading…' : 'Load more'}
          </Button>
        )}
      </CardFooter>
    </>
  )

  if (place === 'popup') {
    // The section that holds it already has a strip and a hairline, so the bar sits in the
    // section's own padding and the rows run to its edges, the way every popup list does.
    return (
      <div ref={listRef} className="flex flex-col">
        <div className="border-b border-b-(length:--hairline) px-(--panel-pad) py-2">{bar}</div>
        {list}
      </div>
    )
  }

  return (
    <div ref={listRef} className="flex flex-col gap-3">
      {bar}

      <Card>
        {coverage?.oldestFact && (
          <CardHeader>
            <Coverage coverage={coverage} />
          </CardHeader>
        )}
        {list}
      </Card>
    </div>
  )
}

/**
 * Whether a row is the entry the address names. A decision's second fact is shown inside the row
 * for the decision rather than on its own (spec 5.3.2), so a link to it -- a case file's to the ban
 * pressed in Modbot -- names the row that holds it. So does a link to another source's record of
 * the same fact, which is shown in the same row.
 */
function isNamed(row: FactRow, factId: string | null): boolean {
  if (!factId) return false
  return [row.entry, ...row.also].some(
    (entry) => String(entry.id) === factId || (entry.linked ?? []).some((fact) => String(fact.id) === factId),
  )
}

/** The command palette's search, narrowed to people: VRChat and Discord, since either can be what an entry is about. */
async function searchPeople(words: string): Promise<FilterOption[]> {
  const found = await api.search(words)
  return [
    ...found.people.map((p) => ({ value: p.userId, label: p.displayName ?? p.userId, detail: p.displayName ? p.userId : null })),
    ...found.discordPeople.map((p) => ({ value: p.userId, label: p.displayName, detail: `Discord · @${p.username}` })),
  ]
}

/** The command palette's search, narrowed to worlds. */
async function searchWorlds(words: string): Promise<FilterOption[]> {
  const found = await api.search(words)
  return found.worlds.map((w) => ({ value: w.worldId, label: w.name ?? w.worldId, detail: w.name ? w.worldId : null }))
}

/**
 * Scrolls the row the address names to the middle of the screen, once. Both forms of a row ask:
 * the one that is hidden has no place on the screen, so only the one being read moves.
 */
function useBroughtIntoView<T extends HTMLElement>(marked: boolean) {
  const row = useRef<T>(null)
  const brought = useRef(false)

  useEffect(() => {
    if (!marked || brought.current) return
    brought.current = true
    row.current?.scrollIntoView({ block: 'center' })
  }, [marked])

  return row
}

/** A clip that was missed stands out, an attached one reads as good, and the rest are neutral. */
const CLIP_VARIANT = {
  Asked: 'outline',
  Attached: 'ok',
  UploadFailed: 'warn',
  CouldNotCut: 'warn',
  DidNotAnswer: 'warn',
  ClipsOff: 'outline',
  NotInInstance: 'outline',
  NotRecording: 'warn',
} as const

/**
 * What happened, as a sentence, how many events a group of them stands for, how many facts it
 * stands for when it is one decision of several, and how an action's clip went.
 */
function Sentence({ row, count, onCause }: { row: FactRow; count?: number; onCause: (cause: AuditCause) => void }) {
  const { entry } = row
  // A group stands for several actions, so one action's clip says nothing about it. Each event
  // inside the opened group shows its own.
  const clip = count === undefined ? rowClip(row) : null
  // The same goes for what caused it: each event inside the opened group shows its own.
  const causes = count === undefined ? rowCauses(row) : []

  return (
    <>
      {/* Payload text is user-controlled (spec 5.3). The sentence renders it as text, never as
          markup. */}
      <FactSentence entry={entry} />
      {count !== undefined && (
        <Badge variant="secondary" className="ml-2 align-middle">
          <span className="font-mono">×{count}</span>
        </Badge>
      )}
      {/* One decision, several facts. The row is the decision; opening it shows every fact. */}
      {entry.linked && entry.linked.length > 0 && (
        <Badge variant="secondary" className="ml-2 align-middle">
          <span className="font-mono">{entry.linked.length + 1}</span> facts
        </Badge>
      )}
      {clip && (
        <Badge variant={CLIP_VARIANT[clip.status]} className="ml-2 align-middle">
          {clip.label}
          {clip.detail && ` · ${clip.detail}`}
        </Badge>
      )}
      {/* A rule's name is text the owner typed: rendered as text, like every name on the page. */}
      {causes.map((cause) => (
        <Badge key={`${cause.feature}\n${cause.ruleId}`} asChild variant="outline" className="ml-2 max-w-full align-middle">
          <button type="button" onClick={() => onCause(cause)} className="cursor-pointer hover:bg-muted">
            <span className="truncate">{causeWords(cause)}</span>
          </button>
        </Badge>
      ))}
    </>
  )
}

/**
 * One fact on a phone: the sentence on top, because it is what the page is for, then the sources
 * and when, muted. A tap opens the same detail the table's row does, under it.
 */
function NarrowFact({
  row: { entry, also },
  sources,
  count,
  nested = false,
  from,
  marked,
  open,
  onToggle,
  onCause,
}: {
  row: FactRow
  /** The sources to badge: the row's own, or every source in a group. */
  sources: string[]
  /** How many events the row stands for, when it is a group of them: opening it lists them. */
  count?: number
  /** One event inside an opened group. */
  nested?: boolean
  /** The person's account the row was found under, in a person's list. */
  from?: string
  marked: boolean
  open: boolean
  onToggle: () => void
  /** A click on what caused the row. */
  onCause: (cause: AuditCause) => void
}) {
  const row = useBroughtIntoView<HTMLLIElement>(marked)

  return (
    <NarrowRow
      ref={row}
      main={<Sentence row={{ entry, also }} count={count} onCause={onCause} />}
      facts={[
        <span key="sources" className="inline-flex gap-1">
          {sources.map((source) => (
            <SourceBadge key={source} source={source} />
          ))}
        </span>,
        ...(from ? [<span key="from">{from}</span>] : []),
        <FactTime key="when" entry={entry} withDay={!nested} />,
      ]}
      onOpen={onToggle}
      open={open}
      hasLinks
      className={cn(nested && 'bg-muted/30 pl-8', marked && 'bg-accent')}
    >
      {open && count === undefined && (
        <div>
          <EntryDetail entry={entry} />
          {also.map((seen) => (
            <EntryDetail key={seen.id} entry={seen} around={false} />
          ))}
        </div>
      )}
    </NarrowRow>
  )
}

/**
 * One fact, as a sentence, and everything it holds underneath when the row is opened.
 *
 * It used to print the raw type and then the subject and the actor as ids in two more columns,
 * which is three things to read and none of them words. The sentence names who did what to whom
 * and where, and every name in it opens its own popup (see components/factSentence.tsx).
 * Clicking the row itself, anywhere that is not one of those names, opens the entry's detail
 * below it: every column, the diff, the snapshot, and the JSON.
 *
 * A fact two sources both recorded is one row with both badges, and opening it shows each
 * source's own entry, one under the other, so neither record is hidden by the merge.
 *
 * A run of the same thing to the same person in one minute is one row with a count (lib/factRows,
 * `groupRuns`). Opening it lists its events as rows of their own, each opening to its details.
 */
function Row({
  row: { entry, also },
  sources,
  count,
  nested = false,
  from,
  marked,
  open,
  onToggle,
  onCause,
  ...rowAttributes
}: {
  row: FactRow
  /** The sources to badge: the row's own, or every source in a group. */
  sources: string[]
  /** How many events the row stands for, when it is a group of them: opening it lists them. */
  count?: number
  /** One event inside an opened group. */
  nested?: boolean
  /** The person's account the row was found under, in a person's list. */
  from?: string
  marked: boolean
  open: boolean
  onToggle: () => void
  /** A click on what caused the row. */
  onCause: (cause: AuditCause) => void
  'data-row-index'?: number
  'data-selected'?: boolean | undefined
  'aria-selected'?: boolean
}) {
  const row = useBroughtIntoView<HTMLTableRowElement>(marked)

  return (
    <>
      <Tr
        ref={row}
        {...rowAttributes}
        onClick={(e) => {
          // A name inside the sentence opens its popup; the rest of the row opens the entry.
          if ((e.target as HTMLElement).closest('a, button, summary')) return
          onToggle()
        }}
        aria-expanded={open}
        className={cn(
          'cursor-pointer hover:bg-muted/40 data-[selected]:bg-accent/60',
          nested && 'bg-muted/30',
          marked && 'bg-accent',
        )}
      >
        <Td className={cn('pr-0', nested && 'pl-8')} data-only-desk>
          <ChevronRight
            className={cn('size-3.5 text-muted-foreground transition-transform', open && 'rotate-90')}
            aria-hidden
          />
        </Td>
        <Td>
          <div className="leading-tight">
            <FactTime entry={entry} withDay={!nested} />
          </div>
        </Td>
        <Td>
          <div className={cn('flex flex-wrap gap-1', from && 'items-center')}>
            {sources.map((source) => (
              <SourceBadge key={source} source={source} />
            ))}
            {from && (
              <span className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
                {from}
              </span>
            )}
          </div>
        </Td>
        <Td className="max-w-3xl min-w-[20rem] whitespace-normal" title={entry.type}>
          <Sentence row={{ entry, also }} count={count} onCause={onCause} />
        </Td>
      </Tr>
      {/* No line of its own above: the detail belongs to the row over it. The next row's line
          closes it off. A group lists its events below instead (the caller draws them). */}
      {open && count === undefined && (
        <tr>
          <td colSpan={4} className="p-0">
            <EntryDetail entry={entry} />
            {also.map((seen) => (
              <EntryDetail key={seen.id} entry={seen} around={false} />
            ))}
          </td>
        </tr>
      )}
    </>
  )
}

/**
 * Where the timeline actually starts.
 *
 * Shown always, not on a threshold. The oldest entry on screen looks like the beginning of the
 * history whether or not it is, and while the catch-up is still running it is not even stable.
 */
function Coverage({ coverage }: { coverage: AuditPage['coverage'] }) {
  if (!coverage.oldestFact) return null

  return (
    <span className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
      Oldest recorded entry: <span className="font-mono">{formatDay(coverage.oldestFact)}</span>
      {coverage.catchUpComplete ? '' : ' · catch-up still running'}
    </span>
  )
}
