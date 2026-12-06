import { useCallback, useEffect, useRef, useState } from 'react'
import { Badge } from '@/components/ui/badge'
import { DailyBars, compactNumber, dateTime, minutes } from '@/components/charts'
import { Avatar, RoleChip } from '@/components/discord/DiscordMemberParts'
import { EarlierTexts } from '@/components/EarlierTexts'
import { EmptyRow } from '@/components/PanelGrid'
import { Pager } from '@/components/Pager'
import { Empty, FactList, Field, Note, Panel } from '@/components/subject/shared'
import { Stat, StatStrip } from '@/pages/analytics/shared'
import { api, type DiscordMember } from '@/lib/api'
import type { DiscordMemberRead } from '@/lib/useDiscordMember'
import { formatDay, needsYear } from '@/lib/format'
import { usePageState, type ListPage } from '@/lib/listPage'
import { cn } from '@/lib/utils'
import { useLoad } from '@/lib/useLoad'
import { concernsPerson } from '@/lib/liveRules'
import type { LiveEvent } from '@/lib/liveStream'
import { useLiveVersion } from '@/lib/useLiveVersion'

/**
 * The Discord half of a person: who they are in the server, what happened to them there, and
 * what they wrote.
 *
 * These used to be a popup of their own, opened instead of the VRChat one. They are parts now
 * because a Discord account and a VRChat account are the same human being once they link, and a
 * moderator asking what happened to somebody should not have to know which of their accounts to
 * click (one view per person design §4).
 */

/** The facts that are this account's own history in the server: coming, going, and what was done to them. */
const HISTORY_TYPES = [
  'discord.member.join',
  'discord.member.leave',
  'discord.member.nickname',
  'discord.role.assign',
  'discord.role.unassign',
  'discord.member.ban',
  'discord.member.unban',
  'discord.member.kick',
  'discord.member.timeout',
  'discord.member.timeout.remove',
  'discord.link.create',
  'discord.link.remove',
  // A ban or a role Modbot carried over from VRChat lands on this account without anybody in
  // Discord pressing anything, and without these the history shows a ban from nowhere. The failed
  // copies are the operational log's, so they only show for those who may read it.
  'modbot.copy.ban',
  'modbot.copy.unban',
  'modbot.copy.remove',
  'modbot.copy.role.give',
  'modbot.copy.role.take',
  'modbot.copy.failed',
  // A role a saved list gave or took, for the same reason.
  'modbot.list.role.give',
  'modbot.list.role.take',
  // A role a member picked on a role menu.
  'modbot.rolemenu.role.give',
  'modbot.rolemenu.role.take',
]

/** Who they are in the server: picture, names and the marks. Somebody the bot never saw says so. */
export function DiscordIdentity({ read }: { read: DiscordMemberRead }) {
  const { data, error } = read

  if (error) return <Empty tone="danger" onTryAgain={read.reload}>{error}</Empty>
  if (!data) return <Empty tone="loading" />

  const member = data.member
  if (!member) return <Note>Not seen in the server.</Note>

  const timedOut = data.timedOut

  return (
    <div className="flex flex-col gap-3">
      <div className="flex items-center gap-3">
        <Avatar url={member.avatarUrl} className="size-14" />
        <div className="min-w-0">
          <div className="truncate font-medium">{member.displayName}</div>
          {member.globalName && member.globalName !== member.displayName && (
            <div className="truncate text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
              {member.globalName}
            </div>
          )}
          <div className="truncate text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
            @{member.username}
          </div>
        </div>
      </div>

      <div className="flex flex-wrap gap-1">
        {member.leftAt ? <Badge variant="outline">Left</Badge> : <Badge variant="secondary">In server</Badge>}
        {member.isBot && <Badge variant="outline">Bot</Badge>}
        {member.isPending && <Badge variant="outline">Pending</Badge>}
        {timedOut && <Badge variant="destructive">Timed out</Badge>}
      </div>
    </div>
  )
}

/** The dates and roles, at the top of the Discord tab. */
function DiscordDetails({ member, timedOut }: { member: DiscordMember; timedOut: boolean }) {
  return (
    <Panel title="Details">
      <div className="flex flex-wrap gap-x-6 gap-y-2">
        {member.joinedAt && (
          <Field label="Joined">
            <span className="font-mono">{formatDay(member.joinedAt)}</span>
          </Field>
        )}
        {member.leftAt && (
          <Field label="Left">
            <span className="font-mono">{formatDay(member.leftAt)}</span>
          </Field>
        )}
        {timedOut && member.timedOutUntil && (
          <Field label="Timed out until">
            <span className="font-mono">{dateTime(member.timedOutUntil)}</span>
          </Field>
        )}
        {member.boostingSince && (
          <Field label="Boosting since">
            <span className="font-mono">{formatDay(member.boostingSince)}</span>
          </Field>
        )}
      </div>

      {member.roles.length > 0 && (
        <Field label="Roles">
          <span className="mt-0.5 flex flex-wrap gap-1">
            {member.roles.map((r) => (
              <RoleChip key={r.id} id={r.id} name={r.name} color={r.color} />
            ))}
          </span>
        </Field>
      )}
    </Panel>
  )
}

/**
 * Coming, going, renames, roles, timeouts, bans, links and what Modbot copied over from VRChat:
 * this account's own history in the server.
 *
 * @param children Drawn between the details and the history -- the activity charts, which need a
 *   different permission from this and so are handed in by the caller that checked it.
 */
export function DiscordHistory({
  id,
  read,
  children,
}: {
  id: string
  read: DiscordMemberRead
  children?: React.ReactNode
}) {
  const live = useLiveVersion(useCallback((event: LiveEvent) => concernsPerson(event, id, 'Discord'), [id]))
  const load = useCallback(
    () => api.audit({ subject: id, subjectPlatform: 'Discord', type: HISTORY_TYPES, limit: 100 }),
    [id],
  )
  const { data, error, reload } = useLoad(load, live)

  return (
    <div className="flex min-h-0 flex-col">
      {read.data?.member && <DiscordDetails member={read.data.member} timedOut={read.data.timedOut} />}

      <MemberProfile id={id} />

      {children}

      <Panel title="In the server" flush>
        {error && <EmptyRow tone="danger" onTryAgain={reload}>{error}</EmptyRow>}
        {!error && !data && <EmptyRow tone="loading" />}
        {data && <FactList entries={data.entries} empty="Nothing recorded yet." now={data.now} />}
      </Panel>
    </div>
  )
}

const PROFILE_LEVELS = { 'only-me': 'Only me', staff: 'Staff', members: 'Members' }

/** What the member filled in with /profile. Staff read every answer, including the ones kept to the member alone. */
function MemberProfile({ id }: { id: string }) {
  const load = useCallback(() => api.discordMemberProfile(id), [id])
  const { data, error, reload } = useLoad(load)

  return (
    <Panel title="Profile" flush>
      {error && <EmptyRow tone="danger" onTryAgain={reload}>{error}</EmptyRow>}
      {!error && !data && <EmptyRow tone="loading" />}
      {data && data.lines.length === 0 && <EmptyRow>Nothing filled in.</EmptyRow>}
      {data && (
        <ul className="flex flex-col">
          {data.lines.map((line) => (
            <li
              key={line.fieldId}
              className="flex flex-wrap items-baseline gap-x-3 gap-y-0.5 border-t border-t-(length:--hairline) px-(--panel-pad) py-1.5 first:border-t-0"
              style={{ fontSize: 'var(--text-small)' }}
            >
              <span className="w-full text-muted-foreground sm:w-40 sm:shrink-0">{line.name}</span>
              <span className="min-w-0 flex-1 break-words">{line.answer}</span>
              <Badge variant="outline">{PROFILE_LEVELS[line.visibility]}</Badge>
            </li>
          ))}
          <li
            className="flex flex-wrap items-baseline gap-x-3 gap-y-0.5 border-t border-t-(length:--hairline) px-(--panel-pad) py-1.5"
            style={{ fontSize: 'var(--text-small)' }}
          >
            <span className="w-full text-muted-foreground sm:w-40 sm:shrink-0">Findable</span>
            <span className="min-w-0 flex-1">{data.findable ? 'On' : 'Off'}</span>
          </li>
        </ul>
      )}
    </Panel>
  )
}

const MESSAGE_PAGE = 50

export function DiscordMessages({ id, at }: { id: string; at?: string | null }) {
  const paging = usePageState()

  // The server works out which page holds the message asked for, so a link lands on it rather than
  // on the newest page. Paging by hand afterwards drops the anchor.
  const [anchored, setAnchored] = useState(Boolean(at))
  const load = useCallback(
    () => api.discordMemberMessages(id, paging.page, MESSAGE_PAGE, anchored ? at ?? undefined : undefined),
    [id, paging.page, at, anchored],
  )
  const { data, error, reload } = useLoad(load)

  if (error) return <Panel title="Messages" flush><EmptyRow tone="danger" onTryAgain={reload}>{error}</EmptyRow></Panel>
  if (!data) return <Panel title="Messages" flush><EmptyRow tone="loading" /></Panel>

  const pages = Math.max(1, Math.ceil(data.total / data.pageSize))

  // Turning a page by hand leaves the linked message behind, so the anchor goes with it. The page
  // turned from is the one the server answered with, which is where the linked message was found.
  const shown: ListPage = {
    page: data.page,
    goTo: (to) => {
      setAnchored(false)
      paging.goTo(to)
    },
    restart: () => {
      setAnchored(false)
      paging.restart()
    },
  }

  return (
    <div className="flex min-h-0 flex-col">
      {data.messages.length === 0 ? (
        <Empty>No messages stored.</Empty>
      ) : (
        <ol className={cn('flex shrink-0 flex-col', pages <= 1 && 'border-b border-b-(length:--hairline)')}>
          {data.messages.map((m) => (
            <Message key={m.messageId} marked={anchored && m.messageId === at}>
              <div className="flex flex-wrap items-center gap-2">
                <span className="font-medium" title={m.channelId}>
                  #{m.channelName ?? m.channelId}
                </span>
                {m.threadId && (
                  <span className="text-muted-foreground" title={m.threadId}>
                    › {m.threadName ?? m.threadId}
                  </span>
                )}
                {m.editedAt && (
                  <Badge variant="outline" title={dateTime(m.editedAt)}>
                    Edited
                  </Badge>
                )}
                {m.deletedAt && (
                  <Badge variant="destructive" title={dateTime(m.deletedAt)}>
                    Deleted
                  </Badge>
                )}
                <span className="flex-1" />
                <span className="font-mono text-muted-foreground">
                  {dateTime(m.sentAt)}
                </span>
              </div>

              {m.text ? (
                <p className="mt-1 whitespace-pre-wrap break-words">{m.text}</p>
              ) : m.attachments.length === 0 ? (
                <p className="mt-1 text-muted-foreground">No text</p>
              ) : null}

              <EarlierTexts earlier={m.earlier} />

              {m.attachments.length > 0 && (
                <ul className="mt-1 flex flex-wrap gap-2 text-muted-foreground">
                  {m.attachments.map((a, i) => (
                    <li key={`${a.name}:${i}`}>
                      {a.url ? (
                        <a href={a.url} target="_blank" rel="noreferrer noopener" className="underline underline-offset-2">
                          {a.name}
                        </a>
                      ) : (
                        a.name
                      )}
                    </li>
                  ))}
                </ul>
              )}
            </Message>
          ))}
        </ol>
      )}

      <Pager at={shown} pages={pages} />
    </div>
  )
}

/** One message. A message somebody was sent a link to is marked and brought into view. */
function Message({ marked, children }: { marked: boolean; children: React.ReactNode }) {
  const row = useRef<HTMLLIElement>(null)
  const brought = useRef(false)

  useEffect(() => {
    if (!marked || brought.current) return
    brought.current = true
    row.current?.scrollIntoView({ block: 'center' })
  }, [marked])

  return (
    <li
      ref={row}
      className={cn('border-t border-t-(length:--hairline) px-(--panel-pad) py-2 first:border-t-0', marked && 'bg-accent')}
      style={{ fontSize: 'var(--text-small)' }}
    >
      {children}
    </li>
  )
}

const sum = (points: { value: number }[]) => points.reduce((total, p) => total + p.value, 0)

export function DiscordMetrics({ id }: { id: string }) {
  const live = useLiveVersion(useCallback((event: LiveEvent) => concernsPerson(event, id, 'Discord'), [id]))
  const load = useCallback(() => api.discordMemberMetrics(id), [id])
  const { data, error, reload } = useLoad(load, live)

  if (error) return <Panel title="Discord" flush><EmptyRow tone="danger" onTryAgain={reload}>{error}</EmptyRow></Panel>
  if (!data) return <Panel title="Discord" flush><EmptyRow tone="loading" /></Panel>

  const from = data.messagesPerDay[0]?.day ?? ''
  const to = data.messagesPerDay[data.messagesPerDay.length - 1]?.day ?? ''

  return (
    <>
      <Panel title="Activity" flush>
        <StatStrip className="m-0 md:grid-cols-3 xl:grid-cols-3">
          <Stat label="Messages, 30d" value={compactNumber(sum(data.messagesPerDay))} />
          <Stat label="Voice, 30d" value={minutes(sum(data.voiceMinutesPerDay))} />
          <Stat label="Messages, all time" value={compactNumber(data.messagesAllTime)} />
          <Stat label="Voice, all time" value={minutes(data.voiceMinutesAllTime)} />
          <Stat label="First seen" value={data.firstSeenAt ? formatDay(data.firstSeenAt) : '—'} />
          <Stat label="Joined" value={data.joinedAt ? formatDay(data.joinedAt) : '—'} />
        </StatStrip>
      </Panel>

      <Panel title="Messages per day">
        <DailyBars
          from={from}
          to={to}
          series={[{ key: 'messages', label: 'Messages', one: 'Message', points: data.messagesPerDay, slot: 1 }]}
        />
      </Panel>

      <Panel title="Voice minutes per day">
        <DailyBars
          from={from}
          to={to}
          series={[{ key: 'voice', label: 'Minutes', one: 'Minute', points: data.voiceMinutesPerDay, slot: 2 }]}
        />
      </Panel>

      <Panel title="Joined and left" flush={data.history.length === 0}>
        {data.history.length === 0 ? (
          <EmptyRow>Nothing recorded.</EmptyRow>
        ) : (
          <ol className="flex flex-col gap-1" style={{ fontSize: 'var(--text-small)' }}>
            {data.history.map((h, i) => (
              <li key={`${h.at}:${i}`} className="flex gap-2">
                <span className="w-14 font-medium">{h.change === 'joined' ? 'Joined' : 'Left'}</span>
                <span className="font-mono text-muted-foreground">
                  {h.before
                    ? `${dateTime(h.at, needsYear(h.at, h.before))} – ${dateTime(h.before, needsYear(h.at, h.before))}`
                    : dateTime(h.at)}
                </span>
              </li>
            ))}
          </ol>
        )}
      </Panel>
    </>
  )
}
