import { Children, Fragment, useEffect, useState, type ReactNode } from 'react'
import { AlertsCard } from '@/components/alerts/AlertsCard'
import { EmptyRow, PanelGrid } from '@/components/PanelGrid'
import { Ago } from '@/components/Freshness'
import { Row } from '@/components/ui/fact-row'
import { Card, CardAction, CardContent, CardFooter, CardHeader, CardTitle } from '@/components/ui/card'
import { Table, Td, Th, Tr } from '@/components/ui/data-table'
import { statusOf } from '@/lib/gate'
import { discordState, DOT, TONE, type Tone } from '@/lib/status'
import { timeOfDay, duration, formatDay, dateTimeWithWeekday } from '@/lib/format'
import { dateTime } from '@/components/charts/format'
import { amountText, share } from '@/lib/aiSpend'
import {
  CLIPS,
  companionStanding,
  companionWord,
  LEVEL_LABEL,
  LOG_READING,
  MICROPHONE,
  OVERLAY,
  STANDING_LABEL,
  type CompanionWord,
} from '@/lib/companionHealth'
import { ChevronRight } from 'lucide-react'
import {
  api,
  ApiError,
  type AiSpendWarning,
  type BackupHealth,
  type DiscordBotHealth,
  type DiscordChannelProblem,
  type DiscordReadBackHealth,
  type CalendarHealth,
  type AiCallsHealth,
  type CaptchaHealth,
  type CompanionHealthList,
  type DemoStatus,
  type EmailHealth,
  type LogHealth,
  type PausedRule,
  type SyncHealth,
  type TwitchHealth,
  type VRChatGroupPermissionsHealth,
} from '@/lib/api'
import { cn } from '@/lib/utils'
import { bytes } from '@/components/settings/units'
import { vrchatPermissionLabel, vrchatRolesPage } from '@/lib/vrchatPermissions'
import { VRChatPermissionMissing } from '@/components/VRChatPermissionMissing'
import { Empty } from '@/components/ListParts'
import { NotSetUp } from '@/components/calendar/NotSetUp'
import { madeByLabel } from '@/lib/calendar'
import { followLink } from '@/lib/router'
import type { CalendarSetUpPlace } from '@/lib/calendarPlaces'
import { NETWORK_LABEL, postsApi, type PostsHealth } from '@/lib/posts'

/**
 * What the gate and the producers would tell an operator about themselves (spec 4.2.3, 4.3.3).
 *
 * The screen is ordered by how much somebody has to care, not by subsystem: whether VRChat is
 * reachable, then whether the producers are running, then the budgets, then the event types
 * Modbot has seen and not understood.
 *
 * The code keeps the spec's words (gate, producer, bucket, cold stop); the screen says them the
 * way an owner would: what Modbot reads, VRChat request limits, stopped, check.
 */

export function Health() {
  const [health, setHealth] = useState<SyncHealth | null>(null)
  const [databaseReachable, setDatabaseReachable] = useState<boolean | null>(null)
  const [error, setError] = useState<string | null>(null)
  // Bumped by Try again, which reads at once rather than at the next poll.
  const [tries, setTries] = useState(0)

  useEffect(() => {
    let cancelled = false

    const load = () => {
      api
        .databaseHealth()
        .then((ok) => !cancelled && setDatabaseReachable(ok))
        .catch(() => !cancelled && setDatabaseReachable(null))

      return api
        .syncHealth()
        .then((next) => {
          if (!cancelled) {
            setHealth(next)
            setError(null)
          }
        })
        .catch((e: unknown) => {
          if (cancelled) return
          setError(
            e instanceof ApiError && e.status === 403
              ? "You do not have permission to see Modbot's health."
              : "Could not load Modbot's health.",
          )
        })
    }

    void load()

    // Polled rather than pushed. The numbers move on the producers' own schedule, and a screen
    // somebody leaves open should not go stale into a decision.
    const timer = setInterval(() => void load(), 20_000)

    return () => {
      cancelled = true
      clearInterval(timer)
    }
  }, [tries])

  const loaded = health !== null

  // The status rows at the foot of the sidebar open this page at one part: `/health#discord`.
  // Waiting for the answer matters -- before it arrives the card the address names is not drawn
  // yet, and a scroll to nothing leaves the operator at the top of the page wondering.
  useEffect(() => {
    const scroll = () => {
      const id = window.location.hash.slice(1)
      if (id) document.getElementById(id)?.scrollIntoView({ block: 'start' })
    }

    if (loaded) scroll()

    window.addEventListener('hashchange', scroll)
    window.addEventListener('popstate', scroll)

    return () => {
      window.removeEventListener('hashchange', scroll)
      window.removeEventListener('popstate', scroll)
    }
  }, [loaded])

  if (error) {
    return (
      <Empty
        tone="danger"
        onTryAgain={() => {
          setError(null)
          setTries((n) => n + 1)
        }}
      >
        {error}
      </Empty>
    )
  }
  if (!health) return <Empty tone="loading" />

  const status = statusOf(health.gate.status)

  return (
    <PanelGrid className="grid-cols-1">
      <DemoProgress />

      <AlertsCard />

      <Part
        id="vrchat"
        title="VRChat"
        // No line for the gate's own state name: the headline under it says the same in a sentence.
        state={<State tone={status.tone}>{status.label}</State>}
      >
        <p className="max-w-3xl">{health.gate.headline}</p>
        {health.gate.coldStopEndsAt && (
          <p>
            Next check no earlier than{' '}
            <span className="font-mono">{timeOfDay(health.gate.coldStopEndsAt)}</span>
          </p>
        )}
        {/* Row's value takes its colour from around it and its label stays muted, so the wrapper
            sets the value's tone. */}
        <div className="mt-1 max-w-lg text-foreground">
          <Row
            label="Last signed in"
            value={health.gate.lastSignedInAt ? dateTime(health.gate.lastSignedInAt) : 'Never'}
            mono={!!health.gate.lastSignedInAt}
          />
          <Row label="Sign-ins this hour" value={`${health.gate.signInsInLastHour} of ${health.gate.signInLimit}`} mono />
          {health.gate.signInWait && (
            <div className="text-destructive">
              <Row label="Next sign-in" value={timeOfDay(health.gate.signInWait.retryAt)} mono />
            </div>
          )}
        </div>
        {health.vrChatGroupPermissions && health.vrChatGroupPermissions.missing.length > 0 && (
          <GroupPermissionsMissing permissions={health.vrChatGroupPermissions} />
        )}
      </Part>

      <Database reachable={databaseReachable} backups={health.backups ?? null} now={health.now} />

      {/* One anchor over both AI panels, because either can be the only one on the screen. It is a
          row of the sheet rather than a panel, so the two draw the sheet's lines and no box of
          their own. */}
      <PanelGrid id="ai" className="scroll-mt-20 grid-cols-1 empty:hidden">
        {health.aiSpend && health.aiSpend.length > 0 && <AiSpend warnings={health.aiSpend} />}

        {health.aiCalls &&
          (health.aiCalls.errors > 0 || health.aiCalls.timedOut > 0 || health.aiCalls.fallbacks > 0) && (
            <AiCalls calls={health.aiCalls} />
          )}
      </PanelGrid>

      {health.email && (health.email.queued > 0 || health.email.failed > 0) && <EmailQueue email={health.email} />}
      {health.logs && <Logs logs={health.logs} />}

      {health.captcha && <JoinGateCaptcha captcha={health.captcha} now={health.now} />}

      <Companions now={health.now} />

      {health.discordBot && (
        <DiscordBot
          bot={health.discordBot}
          channels={health.discordChannelProblems ?? []}
          readBack={health.discordReadBack}
          missingManageEvents={health.calendar?.missingManageEvents ?? false}
          missingCreateEvents={health.calendar?.missingCreateEvents ?? false}
          now={health.now}
        />
      )}

      {health.calendar &&
        (health.calendar.problems.length > 0 ||
          (health.calendar.notSetUp?.length ?? 0) > 0 ||
          (health.calendar.duplicates?.length ?? 0) > 0 ||
          !!health.calendar.googleLimitedUntil) && (
        <CalendarProblems calendar={health.calendar} now={health.now} />
      )}

      <PostsCard now={health.now} />

      <TwitchCard now={health.now} />

      {health.pausedRules && health.pausedRules.length > 0 && (
        <PausedRules rules={health.pausedRules} now={health.now} />
      )}

      <Card id="sync" className="scroll-mt-20">
        {/* The warning sits on the producers' own strip, since theirs are the passes not being
            made here. */}
        <CardHeader className={cn(!health.syncRunningInThisProcess && 'bg-warn/10')}>
          <CardTitle>What Modbot reads</CardTitle>
          {!health.syncRunningInThisProcess && (
            <CardAction className="font-medium" style={{ fontSize: 'var(--text-small)' }}>
              <span aria-hidden className="size-2 shrink-0 bg-warn" />
              Sync is not running in this process.
            </CardAction>
          )}
        </CardHeader>

        <div>
          <Producer
            name="Group audit log"
            polledAt={health.auditLogPolledAt}
            now={health.now}
            detail={
              health.auditLogPollRate ? (
                <>
                  Polling every <span className="font-mono">{duration(health.auditLogPollRate.intervalSeconds)}</span>:{' '}
                  {health.auditLogPollRate.reason}
                </>
              ) : undefined
            }
            run={health.lastAuditLogRun}
          />

          <Producer
            name="Group info"
            polledAt={health.groupInfoPolledAt}
            now={health.now}
            run={health.lastGroupInfoRun}
          />

          <Producer
            name="User profiles"
            polledAt={health.userProfilePolledAt}
            now={health.now}
            detail={health.userProfiles ? profileDetail(health.userProfiles, health.now) : undefined}
            run={health.lastUserProfileRun}
          />

          <Producer
            name="User details"
            polledAt={health.userProfilePolledAt}
            now={health.now}
            detail={health.userReads ? userReadDetail(health.userReads, health.now) : undefined}
            run={health.lastUserReadRun ?? null}
          />

          <Producer
            name="Member list"
            polledAt={health.memberSweep?.polledAt ?? null}
            now={health.now}
            detail={sweepDetail(health.memberSweep, health.now, 'members')}
            run={health.memberSweep?.lastRun ?? null}
          />

          <Producer
            name="Ban list"
            polledAt={health.banSweep?.polledAt ?? null}
            now={health.now}
            detail={sweepDetail(health.banSweep, health.now, 'bans')}
            run={health.banSweep?.lastRun ?? null}
          />
        </div>

        <CardFooter className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
          <p>
            {health.auditLogCatchUpComplete ? (
              health.auditLogHistoryHorizon ? (
                <>
                  Audit log catch-up finished · <Count n={health.auditLogHistoryHorizon.entriesRead} what="entries read" />
                </>
              ) : (
                'Audit log catch-up finished'
              )
            ) : (
              'Audit log catch-up running'
            )}
            {health.auditLogSyncedThrough && (
              <>
                {' · synced through '}
                <span className="font-mono">{formatDay(health.auditLogSyncedThrough)}</span>
              </>
            )}
          </p>
        </CardFooter>
      </Card>

      {health.cloudReport && <CloudReport report={health.cloudReport} now={health.now} />}

      <Card>
        <CardHeader>
          <CardTitle>VRChat request limits</CardTitle>
        </CardHeader>

        {health.buckets.length === 0 ? (
          <EmptyRow>None used yet.</EmptyRow>
        ) : (
          <Table
            pinFirst
            head={
              <>
                <Th>Limit</Th>
                <Th className="text-right">Requests a second</Th>
                <Th className="text-right">Speed</Th>
                <Th className="text-right">Times refused</Th>
                <Th>State</Th>
              </>
            }
          >
            {health.buckets.map((bucket) => (
              <Tr key={bucket.name}>
                <Td className="font-mono">{bucket.name}</Td>
                <Td className="text-right font-mono">{bucket.effectiveRatePerSecond.toFixed(3)}</Td>
                <Td className={cn('text-right font-mono', bucket.budgetMultiplier < 1 && 'text-warn')}>
                  {bucket.budgetMultiplier.toFixed(2)}×
                </Td>
                <Td className="text-right font-mono">{bucket.rateLimitHits}</Td>
                <Td>
                  {bucket.alerting ? (
                    <State tone="bad">given up, needs you</State>
                  ) : bucket.isColdStopped ? (
                    <State tone="warn">
                      stopped
                      {bucket.stoppedUntil && (
                        <>
                          {' until '}
                          <span className="font-mono">{timeOfDay(bucket.stoppedUntil)}</span>
                        </>
                      )}
                    </State>
                  ) : (
                    <State tone="muted">running</State>
                  )}
                </Td>
              </Tr>
            ))}
          </Table>
        )}
      </Card>

      {health.lanes && health.lanes.length > 0 && (
        <Card>
          <CardHeader>
            <CardTitle>VRChat request lanes</CardTitle>
          </CardHeader>

          <Table
            pinFirst
            head={
              <>
                <Th>Lane</Th>
                <Th className="text-right">Waiting</Th>
                <Th>State</Th>
              </>
            }
          >
            {health.lanes.map((lane) => (
              <Tr key={lane.name}>
                <Td className="font-mono">{lane.name}</Td>
                <Td className={cn('text-right font-mono', lane.waiting > 0 && 'text-warn')}>{lane.waiting}</Td>
                <Td>
                  {lane.isColdStopped ? <State tone="warn">stopped</State> : <State tone="muted">running</State>}
                </Td>
              </Tr>
            ))}
          </Table>
        </Card>
      )}

      <Card>
        <CardHeader>
          <CardTitle>Kinds of audit log entry Modbot does not know</CardTitle>
        </CardHeader>

        {health.unmappedAuditEvents.length === 0 ? (
          <EmptyRow>None seen.</EmptyRow>
        ) : (
          <Table
            head={
              <>
                <Th>Kind</Th>
                <Th className="text-right">Count</Th>
                <Th>Sample</Th>
              </>
            }
          >
            {health.unmappedAuditEvents.map((e) => (
              <Tr key={e.eventType}>
                <Td className="font-mono">{e.eventType}</Td>
                <Td className="text-right font-mono text-muted-foreground">{e.count}×</Td>
                <Td className="w-full min-w-[20rem] whitespace-normal text-muted-foreground">
                  {e.sampleDescription ??
                    (e.sampleEntryId ? <span className="font-mono">{e.sampleEntryId}</span> : '')}
                </Td>
              </Tr>
            ))}
          </Table>
        )}
      </Card>
    </PanelGrid>
  )
}

/**
 * One part of the sheet: its name on the strip with its state beside it and any aside on the
 * right, and the lines about it below. A part with nothing more to say is the strip alone, and
 * then the strip draws no line of its own under it, since the sheet already draws one there.
 */
function Part({
  id,
  title,
  state,
  aside,
  children,
}: {
  id?: string
  title: string
  state?: React.ReactNode
  aside?: React.ReactNode
  children?: React.ReactNode
}) {
  const body = Children.toArray(children).length > 0

  return (
    <Card id={id} className={id ? 'scroll-mt-20' : undefined}>
      <CardHeader className={body ? undefined : 'border-b-0'}>
        <CardTitle>{title}</CardTitle>
        {state}
        {aside && (
          <CardAction className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
            <span>{aside}</span>
          </CardAction>
        )}
      </CardHeader>
      {body && (
        <CardContent className="flex flex-col gap-1 text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
          {children}
        </CardContent>
      )}
    </Card>
  )
}

/** A state in plain words, led by the square in its tone. The words carry it; the square is a glance. */
function State({ tone, children }: { tone: Tone; children: React.ReactNode }) {
  return (
    <span className={cn('inline-flex items-center gap-1.5', TONE[tone])} style={{ fontSize: 'var(--text-small)' }}>
      <span aria-hidden className={cn('size-2 shrink-0', DOT[tone])} />
      {children}
    </span>
  )
}

/** The queue's tiers in the design's order, highest first, with plain names. */
const REASON_LABEL: [key: string, label: string][] = [
  ['SeenInInstance', 'in an instance'],
  ['OpenedInModbot', 'opened in Modbot'],
  ['SeenInFactLog', 'seen in the log'],
  ['ProfileIsOld', 'old'],
  ['NeverRefreshed', 'never refreshed'],
]

/**
 * One line for a sweep. The phase comes first because it is the thing "last ran 9 minutes
 * ago" cannot say: resting for fifteen minutes on purpose and stuck look the same from the age.
 */
function sweepDetail(sweep: SyncHealth['memberSweep'], now: string, what: 'members' | 'bans'): React.ReactNode {
  if (!sweep) return 'Not running'

  const pages = (n: number) => <Count n={n} what={n === 1 ? 'page' : 'pages'} />

  const phase =
    sweep.coldStopped ? (
      'Stopped'
    ) : sweep.phase === 'sweeping' ? (
      <>
        Syncing · {pages(sweep.pagesWalked)} read · at row <span className="font-mono">{sweep.offset.toLocaleString()}</span>
      </>
    ) : sweep.phase === 'resting'
          ? 'Resting'
          : sweep.phase === 'retrying'
            ? 'Retrying'
            : sweep.phase === 'idle'
              ? 'Idle'
              : sweep.phase

  const last = sweep.lastCompletedAt ? (
    <>
      last synced <Ago iso={sweep.lastCompletedAt} now={now} />: <Count n={sweep.count} what={what} />
      {sweep.phase !== 'sweeping' && <>, {pages(sweep.pagesWalked)}</>},{' '}
      <Count n={sweep.rowsChanged} what={sweep.rowsChanged === 1 ? 'row changed' : 'rows changed'} />
    </>
  ) : (
    'not synced yet'
  )

  // Counted since this process started. "Already in the audit log" is a change the list saw that
  // the audit log had recorded first, so the list left it alone.
  const facts = (
    <>
      <Count n={sweep.factsWritten} what="changes recorded" /> ·{' '}
      <Count n={sweep.factsDeduplicated} what="already in the audit log" />
    </>
  )

  const next = sweep.nextPassAt ? (
    <>
      next sync <span className="font-mono whitespace-nowrap">{nextAt(sweep.nextPassAt, now)}</span>
    </>
  ) : null

  return dotted(phase, last, facts, next)
}

/** The profile queue's numbers, as one line. */
function profileDetail(p: NonNullable<SyncHealth['userProfiles']>, now: string): React.ReactNode {
  const reasons = waitingByReason(p.waitingByReason)

  return dotted(
    <Count n={p.knownUsers} what="known" />,
    <Count n={p.neverRefreshed} what="never refreshed" />,
    <Count n={p.notFound} what="no longer on VRChat" />,
    <>
      <Count n={p.waiting} what="waiting" />
      {reasons && <> ({reasons})</>}
    </>,
    <Count n={p.refreshesInLastHour} what="refreshed in the last 1h" />,
    p.oldestRefreshedAt && (
      <>
        oldest refreshed <Ago iso={p.oldestRefreshedAt} now={now} />
      </>
    ),
    p.lastRateLimitedAt && (
      <>
        last rate limited <Ago iso={p.lastRateLimitedAt} now={now} />
      </>
    ),
  )
}

/** The rarer read's numbers, as one line. */
function userReadDetail(u: NonNullable<SyncHealth['userReads']>, now: string): React.ReactNode {
  return dotted(
    <Count n={u.neverRead} what="never read" />,
    <Count n={u.readsInLastHour} what="read in the last 1h" />,
    u.oldestReadAt && (
      <>
        oldest read <Ago iso={u.oldestReadAt} now={now} />
      </>
    ),
    u.lastRateLimitedAt && (
      <>
        last rate limited <Ago iso={u.lastRateLimitedAt} now={now} />
      </>
    ),
  )
}

/** The parts of one line of detail, the empty ones left out and the rest set apart by middle dots. */
function dotted(...parts: React.ReactNode[]): React.ReactNode {
  return parts.filter(Boolean).map((part, i) => (
    <Fragment key={i}>
      {i > 0 && ' · '}
      {part}
    </Fragment>
  ))
}

/** "in 12m" or "any moment now", against the server's clock, in the units every length uses. */
function nextAt(iso: string, now: string): string {
  const seconds = Math.round((Date.parse(iso) - Date.parse(now)) / 1000)
  if (seconds <= 5) return 'any moment now'
  return `in ${duration(seconds)}`
}

function waitingByReason(counts: Record<string, number>): React.ReactNode {
  const parts = REASON_LABEL.filter(([key]) => (counts[key] ?? 0) > 0)
  if (parts.length === 0) return null

  return parts.map(([key, label], i) => (
    <Fragment key={key}>
      {i > 0 && ', '}
      <Count n={counts[key]} what={label} />
    </Fragment>
  ))
}

function CloudReport({
  report,
  now,
}: {
  report: NonNullable<SyncHealth['cloudReport']>
  now: string
}) {
  const state = !report.on ? 'Off' : report.sentAt === null ? 'Not sent yet' : report.ok ? 'Sent' : 'Failed'
  const tone: Tone = !report.on || report.sentAt === null ? 'muted' : report.ok ? 'ok' : 'bad'

  return (
    <Part
      title="Modbot Cloud"
      state={<State tone={tone}>{state}</State>}
      aside={
        <>
          {report.sentAt !== null && (
            <>
              <Ago iso={report.sentAt} now={now} />
              {' · '}
            </>
          )}
          <span className="font-mono">{report.endpoint}</span>
        </>
      }
    >
      {report.on && report.problem && <p className="max-w-3xl">{report.problem}</p>}
    </Part>
  )
}

function Producer({
  name,
  polledAt,
  now,
  detail,
  run,
}: {
  name: string
  polledAt: string | null
  now: string
  detail?: React.ReactNode
  run: SyncHealth['lastAuditLogRun']
}) {
  return (
    <div className="border-b border-b-(length:--hairline) px-(--panel-pad) py-2 last:border-b-0">
      <div className="flex flex-wrap items-baseline gap-x-2">
        <span className="font-medium">{name}</span>
        <span className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
          last checked <Ago iso={polledAt} now={now} />
        </span>
      </div>
      {detail && (
        <p className="mt-0.5 max-w-3xl text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
          {detail}
        </p>
      )}
      {run && (
        <p className="mt-0.5 text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
          Last run: {run.outcome.toLowerCase()}. {run.summary} (
          <span className="font-mono">{run.durationSeconds.toFixed(1)}s</span>, <Ago iso={run.at} now={now} />)
        </p>
      )}
    </div>
  )
}

/**
 * Whether Modbot can reach its database, from the same readiness probe a hosting platform calls,
 * and when it was last backed up (scheduled backups plan, Decided 13).
 */
function Database({
  reachable,
  backups,
  now,
}: {
  reachable: boolean | null
  backups: BackupHealth | null
  now: string
}) {
  const state =
    reachable === null
      ? { label: 'unknown', tone: 'muted' as const }
      : reachable
        ? { label: 'online', tone: 'ok' as const }
        : { label: 'unreachable', tone: 'bad' as const }

  return (
    <Part id="database" title="Database" state={<State tone={state.tone}>{state.label}</State>}>
      {backups && <LastBackup backups={backups} now={now} />}
    </Part>
  )
}

/** The Last backup line: when, how big and checked, or why not. */
function LastBackup({ backups, now }: { backups: BackupHealth; now: string }) {
  const tone =
    backups.state === 'failed' ? 'text-destructive' : backups.state === 'old' ? 'text-warn' : 'text-foreground'

  const good = backups.lastGoodAt && (
    <>
      <Ago iso={backups.lastGoodAt} now={now} />
      {backups.lastGoodBytes !== null && <>, {bytes(backups.lastGoodBytes)}</>}, checked
    </>
  )

  const value =
    backups.state === 'off' ? (
      'Backups are off'
    ) : backups.state === 'failed' ? (
      <>failed: {backups.error}</>
    ) : backups.state === 'noneYet' ? (
      'none yet'
    ) : (
      good
    )

  return (
    <div className={cn('max-w-lg', tone)}>
      <Row
        label="Last backup"
        value={
          <>
            {value}
            {backups.state !== 'off' && backups.sameDisk && ', same disk'}
            {backups.running && ', backing up now'}
          </>
        }
      />
    </div>
  )
}

const CALENDAR_PLACE: Record<string, string> = {
  vrchat: 'VRChat calendar',
  discordEvent: 'Discord event',
  channelPost: 'Channel post',
  cancelPost: 'Cancelled post',
  googleCalendar: 'Google Calendar',
  bluesky: 'Bluesky',
  twitchSchedule: 'Twitch schedule',
  instance: 'Instance',
}

const isSwitchable = (place: string): place is CalendarSetUpPlace =>
  place === 'vrchat' || place === 'instance' || place === 'discordEvent' || place === 'channelPost' || place === 'googleCalendar' || place === 'bluesky' || place === 'twitchSchedule'

/**
 * Moderation rules that stopped themselves (AI moderation design §13.2).
 *
 * A paused rule keeps flagging and quietly stops acting, so nothing else on this screen would say
 * that what the operator asked for is not happening.
 */
function PausedRules({ rules, now }: { rules: PausedRule[]; now: string }) {
  return (
    <Part title="Paused moderation rules">
      {rules.map((r) => (
        <p key={r.ruleId} className="max-w-3xl text-warn">
          {r.ruleName} · {r.reason ?? 'Paused'} (<Ago iso={r.pausedAt} now={now} />)
        </p>
      ))}
    </Part>
  )
}

/**
 * Calendar events that did not publish or whose instance did not open (calendar design §3, §4),
 * places events want that are not set up (§14.3), and Discord events that look like copies of each
 * other, whoever made them (§16), leading to the list on the calendar page.
 */
function CalendarProblems({ calendar, now }: { calendar: CalendarHealth; now: string }) {
  return (
    <Part title="Calendar">
      {calendar.googleLimitedUntil && (
        <p className="max-w-3xl text-warn">Google Calendar · limited until {timeOfDay(calendar.googleLimitedUntil)}</p>
      )}
      {(calendar.notSetUp ?? []).filter(isSwitchable).map((place) => (
        <p key={`not-set-up-${place}`} className="max-w-3xl text-warn">
          {CALENDAR_PLACE[place] ?? place} · <NotSetUp place={place} />
        </p>
      ))}
      {(calendar.duplicates ?? []).map((d) => (
        <p key={`duplicate-${d.copies.map((c) => c.id).join('|')}`} className="max-w-3xl text-warn">
          {d.title} · {dateTimeWithWeekday(d.startsAt)} ·{' '}
          <a href="/calendar" onClick={followLink('/calendar')} className="underline underline-offset-2">
            Possible duplicates in Discord
          </a>{' '}
          ({[...new Set(d.copies.map(madeByLabel))].join(', ')})
        </p>
      ))}
      {calendar.problems.map((p) =>
        p.missingGroupPermission ? (
          <div key={`${p.eventId}-${p.place}`} className="max-w-3xl text-warn">
            {p.title} · {CALENDAR_PLACE[p.place] ?? p.place}
            <VRChatPermissionMissing missing={p.missingGroupPermission} />
          </div>
        ) : (
          <p key={`${p.eventId}-${p.place}`} className="max-w-3xl text-warn">
            {p.title} · {CALENDAR_PLACE[p.place] ?? p.place} · {p.error}
            {p.at && (
              <>
                {' ('}
                <Ago iso={p.at} now={now} />)
              </>
            )}
          </p>
        ),
      )}
    </Part>
  )
}

const HOLD_LABEL = { off: 'Off', notSetUp: 'Not set up' } as const

/**
 * Posts (posts design §5): Paused while all posting is, sites scheduled posts wait on that are off
 * or not set up, failures in the last week and posts looked for longer than fifteen minutes, each
 * leading to the Marketing list. Read with See posts, on its own; somebody without it sees nothing
 * here, and neither does anybody when there is nothing to say.
 */
function PostsCard({ now }: { now: string }) {
  const [health, setHealth] = useState<PostsHealth | null>(null)

  useEffect(() => {
    let cancelled = false
    postsApi
      .health()
      .then((next) => !cancelled && setHealth(next))
      .catch(() => !cancelled && setHealth(null))
    return () => {
      cancelled = true
    }
  }, [now])

  if (
    !health ||
    (!health.paused && health.holds.length === 0 && health.problems.length === 0 && !health.pinError && !health.countsError && !health.repliesError && !health.profileError)
  )
    return null

  return (
    <Part id="posts" title="Posts" state={health.paused ? <State tone="warn">Paused</State> : undefined}>
      {health.holds.map((h) => (
        <p key={`${h.network}-${h.hold}`} className="max-w-3xl text-warn">
          {NETWORK_LABEL[h.network]} · {HOLD_LABEL[h.hold]} · {h.waiting} waiting
        </p>
      ))}
      {health.problems.map((p) => (
        <p key={`${p.postId}-${p.network}`} className="max-w-3xl text-warn">
          <a
            href={p.problem === 'failed' ? '/marketing/failed' : '/marketing/scheduled'}
            onClick={followLink(p.problem === 'failed' ? '/marketing/failed' : '/marketing/scheduled')}
            className="underline underline-offset-2"
          >
            {p.title || 'Untitled'}
          </a>{' '}
          · {NETWORK_LABEL[p.network]} · {p.problem === 'failed' ? (p.error ?? 'Failed') : 'Still looking'}
          {p.missingPermission && <> · Needs {vrchatPermissionLabel(p.missingPermission)}</>}
          {p.at && (
            <>
              {' ('}
              <Ago iso={p.at} now={now} />)
            </>
          )}
        </p>
      ))}
      {health.pinError && (
        <p className="max-w-3xl text-warn">
          Bluesky · Pin the next event · {health.pinError}
          {health.pinErrorAt && (
            <>
              {' ('}
              <Ago iso={health.pinErrorAt} now={now} />)
            </>
          )}
        </p>
      )}
      {health.countsError && (
        <p className="max-w-3xl text-warn">
          Bluesky · Post numbers · {health.countsError}
          {health.countsErrorAt && (
            <>
              {' ('}
              <Ago iso={health.countsErrorAt} now={now} />)
            </>
          )}
        </p>
      )}
      {health.repliesError && (
        <p className="max-w-3xl text-warn">
          Bluesky · Replies and mentions · {health.repliesError}
          {health.repliesErrorAt && (
            <>
              {' ('}
              <Ago iso={health.repliesErrorAt} now={now} />)
            </>
          )}
        </p>
      )}
      {health.profileError && (
        <p className="max-w-3xl text-warn">
          Bluesky · Profile · {health.profileError}
          {health.profileErrorAt && (
            <>
              {' ('}
              <Ago iso={health.profileErrorAt} now={now} />)
            </>
          )}
        </p>
      )}
    </Part>
  )
}

/**
 * Twitch (Twitch design): what Check found wrong, what the last poll found wrong, a limit from
 * Twitch with the time it ends, and Twitch not having answered for a while. Read with See Modbot's
 * log, on its own; nothing is drawn when Twitch is not in use or all is well.
 */
function TwitchCard({ now }: { now: string }) {
  const [health, setHealth] = useState<TwitchHealth | null>(null)

  useEffect(() => {
    let cancelled = false
    api
      .twitchHealth()
      .then((next) => !cancelled && setHealth(next))
      .catch(() => !cancelled && setHealth(null))
    return () => {
      cancelled = true
    }
  }, [now])

  if (!health) return null

  const lines: ReactNode[] = []
  if (health.checkProblem) lines.push(<>Check · {health.checkProblem}</>)
  if (health.pollProblem) lines.push(<>Live · {health.pollProblem}</>)
  if (health.limitedUntil) lines.push(<>Twitch is limiting Modbot · until {timeOfDay(health.limitedUntil)}</>)
  if (health.silent) {
    lines.push(
      <>
        Live · No answer from Twitch
        {health.polledAt && (
          <>
            {' since '}
            <Ago iso={health.polledAt} now={now} />
          </>
        )}
      </>,
    )
  }

  if (lines.length === 0) return null

  return (
    <Part id="twitch" title="Twitch">
      {lines.map((line, i) => (
        <p key={i} className="max-w-3xl text-warn">
          {line}
        </p>
      ))}
    </Part>
  )
}

/** A state word in its label; coloured only when the word is a problem. */
function CompanionState({ words, word }: { words: Record<string, CompanionWord>; word: string | null }) {
  const found = companionWord(words, word)
  if (!found) return <>—</>

  return <span className={found.tone ? TONE[found.tone] : undefined}>{found.label}</span>
}

/**
 * Companions: every paired companion and how it says it is doing, one row each, opening to its last
 * warning and error lines. Read with See Modbot's log, like the rest of the page. A companion that
 * is paused, turned off, closed or never heard from says so in place of an age, and none of the
 * four states beside it is coloured then: they are the last it said, not what it is now.
 */
function Companions({ now }: { now: string }) {
  const [list, setList] = useState<CompanionHealthList | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [open, setOpen] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    api
      .companionHealth()
      .then((next) => {
        if (cancelled) return
        setList(next)
        setError(null)
      })
      .catch((e: unknown) => {
        if (cancelled) return
        setError(
          e instanceof ApiError && e.status === 403
            ? "You do not have permission to see Modbot's health."
            : 'Could not load the companions.',
        )
      })
    return () => {
      cancelled = true
    }
  }, [now])

  if (error) {
    return (
      <Part id="companions" title="Companions">
        <p className="max-w-3xl text-warn">{error}</p>
      </Part>
    )
  }

  if (!list || list.companions.length === 0) return null

  return (
    <Card id="companions" className="scroll-mt-20">
      <CardHeader>
        <CardTitle>Companions</CardTitle>
      </CardHeader>

      <Table
        pinFirst
        head={
          <>
            <Th>Person</Th>
            <Th>Version</Th>
            <Th>Last heard</Th>
            <Th>Log</Th>
            <Th>Clips</Th>
            <Th>Microphone</Th>
            <Th>Overlay</Th>
          </>
        }
      >
        {list.companions.map((c) => {
          const standing = companionStanding(c)
          const isOpen = open === c.deviceId && c.errors.length > 0
          // A state is coloured only while the companion is up and reporting.
          const live = standing === null
          const state = (words: Record<string, CompanionWord>, word: string | null) =>
            live ? <CompanionState words={words} word={word} /> : (companionWord(words, word)?.label ?? '—')

          return (
            <Fragment key={c.deviceId}>
              <Tr>
                <Td className="font-medium">
                  {c.errors.length > 0 ? (
                    <button
                      type="button"
                      aria-expanded={isOpen}
                      onClick={() => setOpen(isOpen ? null : c.deviceId)}
                      className="flex max-w-[16rem] cursor-pointer items-center gap-1.5 text-left"
                    >
                      <ChevronRight
                        className={cn('size-3.5 shrink-0 text-muted-foreground transition-transform', isOpen && 'rotate-90')}
                        aria-hidden
                      />
                      <span className="truncate" title={c.person ?? undefined}>
                        {c.person ?? '—'}
                      </span>
                    </button>
                  ) : (
                    <div className="max-w-[16rem] truncate pl-5" title={c.person ?? undefined}>
                      {c.person ?? '—'}
                    </div>
                  )}
                </Td>
                <Td className="font-mono">{c.version}</Td>
                <Td>
                  {c.lastHeard ? (
                    <>
                      <Ago iso={c.lastHeard} now={list.now} />
                      {standing && <span className="text-muted-foreground"> · {STANDING_LABEL[standing]}</span>}
                      {live && c.quietSince && <span className="text-warn"> · Quiet</span>}
                    </>
                  ) : (
                    <span className="text-muted-foreground">{STANDING_LABEL.noReport}</span>
                  )}
                </Td>
                <Td>{state(LOG_READING, c.logReading)}</Td>
                <Td>{state(CLIPS, c.clips)}</Td>
                <Td>
                  {state(MICROPHONE, c.microphone)}
                  {c.microphoneMissing && <span className={live ? 'text-warn' : undefined}> · Not plugged in</span>}
                </Td>
                <Td>{state(OVERLAY, c.overlay)}</Td>
              </Tr>
              {isOpen && (
                <tr>
                  <td colSpan={7} className="p-0">
                    <ul className="flex flex-col gap-1 px-(--panel-pad) py-2" style={{ fontSize: 'var(--text-small)' }}>
                      {c.errors.map((line, i) => (
                        <li key={i} className="flex flex-wrap gap-x-2">
                          <span className="font-mono whitespace-nowrap text-muted-foreground">{dateTime(line.at)}</span>
                          <span className={line.level === 'error' ? 'text-destructive' : 'text-warn'}>
                            {LEVEL_LABEL[line.level] ?? line.level}
                          </span>
                          <span className="text-muted-foreground">{line.area}</span>
                          <span>{line.what}</span>
                          {line.kind && <span className="font-mono text-muted-foreground">{line.kind}</span>}
                          {line.times > 1 && <span className="font-mono text-muted-foreground">×{line.times}</span>}
                        </li>
                      ))}
                    </ul>
                  </td>
                </tr>
              )}
            </Fragment>
          )
        })}
      </Table>
    </Card>
  )
}

/** The VRChat group permissions Modbot uses that its VRChat account lacks, as last read. */
function GroupPermissionsMissing({ permissions }: { permissions: VRChatGroupPermissionsHealth }) {
  const roles = permissions.roles

  return (
    <p className="max-w-3xl text-warn">
      Missing in the group: {permissions.missing.map(vrchatPermissionLabel).join(', ')}
      {roles !== null && (roles.length === 0 ? ' · No roles' : ` · Roles: ${roles.join(', ')}`)}{' '}
      <a
        href={vrchatRolesPage(permissions.groupId)}
        target="_blank"
        rel="noreferrer"
        className="underline underline-offset-2"
      >
        Change it in VRChat → Group settings → Roles ↗
      </a>
    </p>
  )
}

function DiscordBot({
  bot,
  channels,
  readBack,
  missingManageEvents,
  missingCreateEvents,
  now,
}: {
  bot: DiscordBotHealth
  channels: DiscordChannelProblem[]
  readBack: DiscordReadBackHealth | null
  missingManageEvents: boolean
  missingCreateEvents: boolean
  now: string
}) {
  // Looked up through `discordState` rather than in a Record here. That Record would be a
  // compile-time claim about a value which arrives over HTTP, and the two part company whenever
  // the server sends something this build does not know -- an added state, or an enum written as
  // its number. A miss returns undefined and the next line reads `.tone` off it, which throws
  // during render and takes the whole screen down over one card.
  const state = discordState(bot.state)

  return (
    <Part
      id="discord"
      title="Discord bot"
      state={<State tone={state.tone}>{state.label}</State>}
      aside={
        bot.state === 'Connected' &&
        bot.connectedSince && (
          <>
            since <Ago iso={bot.connectedSince} now={now} /> ·{' '}
            <Count n={bot.commandsRegistered} what="commands registered" />
          </>
        )
      }
    >
      {bot.state !== 'NotConfigured' && (
        <p className="max-w-3xl">
          Posted to Discord: <span className="font-mono">{bot.postedInThisProcess.toLocaleString()}</span>
          {bot.lastPostedAt && (
            <>
              , last <Ago iso={bot.lastPostedAt} now={now} />
            </>
          )}
          {!bot.logChannelConfigured && ' · No channels set'}
        </p>
      )}
      {channels.map((channel) => (
        <p key={channel.channelId} className="max-w-3xl text-warn">
          {channel.name ? `#${channel.name}` : channel.channelId}
          {channel.removed && ' · Removed'}
          {channel.missing.length > 0 && ` · Missing ${channel.missing.join(', ')}`}
          {channel.lastError && (
            <>
              {` · ${channel.lastError}`}
              {channel.lastErrorAt && (
                <>
                  {' ('}
                  <Ago iso={channel.lastErrorAt} now={now} />)
                </>
              )}
            </>
          )}
        </p>
      ))}
      {(missingCreateEvents || missingManageEvents) && (
        <p className="max-w-3xl text-warn">
          Missing {[missingCreateEvents && 'Create Events', missingManageEvents && 'Manage Events'].filter(Boolean).join(' and ')}
        </p>
      )}
      {bot.missingIntents && bot.missingIntents.length > 0 && (
        <p className="max-w-3xl text-destructive">
          Intents off in the Developer Portal: {bot.missingIntents.join(', ')}
        </p>
      )}
      {readBack && readBack.channels > 0 && (
        <p className="max-w-3xl">
          Message history read back: <span className="font-mono">{readBack.finished.toLocaleString()}</span> of{' '}
          <Count n={readBack.channels} what="channels and threads" /> ·{' '}
          <Count n={readBack.messagesStored} what="messages stored" />
          {readBack.noAccess > 0 && (
            <>
              {' · '}
              <Count n={readBack.noAccess} what="without access" />
            </>
          )}
        </p>
      )}
      {readBack?.lastError && (
        <p className="max-w-3xl">
          Last reading problem
          {readBack.lastErrorAt && (
            <>
              {' ('}
              <Ago iso={readBack.lastErrorAt} now={now} />)
            </>
          )}
          : {readBack.lastError}
        </p>
      )}
      {bot.lastError && (
        <p className="max-w-3xl">
          Last problem
          {bot.lastErrorAt && (
            <>
              {' ('}
              <Ago iso={bot.lastErrorAt} now={now} />)
            </>
          )}
          : {bot.lastError}
        </p>
      )}
    </Part>
  )
}

/**
 * How far the demo's data has got. Nothing on a deployment that is not a demo, and nothing on a
 * demo whose data is already complete.
 */
function DemoProgress() {
  const [demo, setDemo] = useState<DemoStatus | null>(null)

  useEffect(() => {
    let cancelled = false

    const load = () =>
      api
        .demoStatus()
        .then((next) => {
          if (!cancelled) setDemo(next)
        })
        .catch(() => undefined)

    void load()

    const timer = setInterval(() => void load(), 3000)

    return () => {
      cancelled = true
      clearInterval(timer)
    }
  }, [])

  if (!demo?.on || !demo.busy) return null

  return (
    <Part
      title="Demo data"
      state={
        <span className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
          {demo.step}
          {demo.total > 0 ? ` — ${demo.done.toLocaleString()} of ${demo.total.toLocaleString()}` : ''}
        </span>
      }
    />
  )
}

/**
 * AI spend limits for everyone or a feature that are at 80%, estimated to be passed this month, or
 * reached (AI chat design §10.7). Shown only when there is one, in the Discord bot card's line
 * format: amber while close, red once reached.
 */
function AiSpend({ warnings }: { warnings: AiSpendWarning[] }) {
  const reached = warnings.some((w) => w.reached)

  return (
    <Part
      title="AI spend"
      state={<State tone={reached ? 'bad' : 'warn'}>{reached ? 'limit reached' : 'close to a limit'}</State>}
    >
      {warnings.map((w) => (
        <p
          key={`${w.appliesTo}:${w.feature ?? ''}:${w.period}`}
          className={cn('max-w-3xl tabular-nums', w.reached ? 'text-destructive' : 'text-warn')}
        >
          {w.appliesTo === 'everyone' ? 'Everyone' : (w.label ?? w.feature)}
          {` · ${w.period === 'day' ? 'daily' : 'monthly'} ${w.unit === 'tokens' ? 'token ' : ''}limit`}
          {` · ${amountText(w.spent, w.unit)} of ${amountText(w.limit, w.unit)} (${share(w.spent, w.limit)})`}
          {w.partUnknown && ' + unknown'}
          {w.estimate !== null && ` · estimate ${amountText(w.estimate, w.unit)} (${share(w.estimate, w.limit)})`}
        </p>
      ))}
    </Part>
  )
}

/**
 * AI calls over the last hour: how many failed, how many ran out of time, and which model is
 * answering while the fallback is in use. Shown only when there is something wrong.
 */
function AiCalls({ calls }: { calls: AiCallsHealth }) {
  const failing = calls.errors + calls.timedOut > 0

  return (
    <Part
      title="AI"
      state={<State tone={failing ? 'bad' : 'warn'}>{failing ? 'calls failing' : 'on the fallback model'}</State>}
    >
      <p className={cn('max-w-3xl tabular-nums', failing ? 'text-destructive' : 'text-warn')}>
        {`${calls.calls} calls in the last 1h`}
        {calls.errors > 0 && ` · ${calls.errors} failed`}
        {calls.timedOut > 0 && ` · ${calls.timedOut} timed out`}
        {calls.fallbacks > 0 && ` · ${calls.fallbacks} on the fallback`}
        {calls.answeringModel && ` · answering: ${calls.answeringModel}`}
      </p>
    </Part>
  )
}

/** The join gate's captcha. Shown only while it is not set up, or its check is failing. */
function JoinGateCaptcha({ captcha, now }: { captcha: CaptchaHealth; now: string }) {
  return (
    <Part
      title="Join gate"
      state={<State tone="bad">{captcha.notSetUp ? 'captcha not set up' : 'captcha check failing'}</State>}
    >
      {captcha.failedAt && (
        <p className="max-w-3xl text-destructive">
          Last failed <Ago iso={captcha.failedAt} now={now} />
        </p>
      )}
    </Part>
  )
}

function EmailQueue({ email }: { email: EmailHealth }) {
  return (
    <Part
      title="Email"
      state={
        <State tone={email.failed > 0 ? 'bad' : 'warn'}>{email.failed > 0 ? 'emails failed' : 'emails queued'}</State>
      }
    >
      <p className="max-w-3xl tabular-nums text-warn">
        <Count n={email.queued} what="queued" />
        {email.nextSendAt && (
          <>
            {' · next at '}
            <span className="font-mono whitespace-nowrap">{dateTime(email.nextSendAt)}</span>
          </>
        )}
        {email.failed > 0 && (
          <>
            {' · '}
            <Count n={email.failed} what="failed" />
          </>
        )}
      </p>
    </Part>
  )
}

function Logs({ logs }: { logs: LogHealth }) {
  const storeProblem = logs.storeError !== null || logs.storedDropped > 0
  const cloudProblem = logs.sendingToCloud && (logs.cloudError !== null || logs.cloudDropped > 0)

  const cloudState = !logs.cloudAllowed || !logs.sendingToCloud ? (
    'Off'
  ) : logs.cloudSentAt ? (
    <>
      Last sent <span className="font-mono whitespace-nowrap">{dateTime(logs.cloudSentAt)}</span>
    </>
  ) : logs.cloudRegistered ? (
    'Nothing sent yet'
  ) : (
    'Not registered yet'
  )

  return (
    <Part title="Modbot's log">
      {/* As on the VRChat part, each value takes its tone from a wrapper and its label stays muted. */}
      <div className="max-w-lg">
        <div className={storeProblem ? 'text-warn' : 'text-foreground'}>
          <Row
            label="Stored"
            value={
              <>
                {logs.storing ? <Count n={logs.storedWritten} what="written" /> : 'Not writing'}
                {logs.storedDropped > 0 && <> · <Count n={logs.storedDropped} what="dropped" /></>}
              </>
            }
          />
        </div>
        <div className={cloudProblem ? 'text-warn' : 'text-foreground'}>
          <Row
            label="To Modbot Cloud"
            value={
              <>
                {cloudState}
                {logs.sendingToCloud && logs.cloudWaiting > 0 && <> · <Count n={logs.cloudWaiting} what="waiting" /></>}
                {logs.cloudDropped > 0 && <> · <Count n={logs.cloudDropped} what="dropped" /></>}
              </>
            }
          />
        </div>
      </div>
      {/* An error is a sentence, so it reads from the left on a line of its own under the counts,
          like the Discord bot's last problem, and not squeezed into a right-aligned value. */}
      {logs.storeError && <p className="max-w-3xl text-warn">{logs.storeError}</p>}
      {logs.sendingToCloud && logs.cloudError && <p className="max-w-3xl text-warn">{logs.cloudError}</p>}
    </Part>
  )
}

/** "18,234 written": the number in mono, kept on one line with its word. */
function Count({ n, what }: { n: number; what: string }) {
  return (
    <span className="whitespace-nowrap">
      <span className="font-mono">{n.toLocaleString()}</span> {what}
    </span>
  )
}
