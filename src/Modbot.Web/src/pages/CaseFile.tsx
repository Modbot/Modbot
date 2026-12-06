import { useCallback, useEffect, useState } from 'react'
import { changesCases } from '@/lib/liveRules'
import { useLiveVersion } from '@/lib/useLiveVersion'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Fact } from '@/components/ui/fact-row'
import { Card, CardAction, CardContent, CardFooter, CardHeader, CardTitle } from '@/components/ui/card'
import { Textarea } from '@/components/ui/textarea'
import { EmptyRow, PanelGrid } from '@/components/PanelGrid'
import { EvidenceGallery } from '@/components/EvidenceGallery'
import { Ago } from '@/components/Freshness'
import { Markdown } from '@/components/Markdown'
import { ReasonButtons, WrittenReasonBox } from '@/components/CaseFileForm'
import { SubjectLink } from '@/components/facts'
import { OtherTags } from '@/components/ProfileBadges'
import { ProfileHeader } from '@/components/ProfileHeader'
import {
  api,
  ApiError,
  type BanReasonView,
  type CaseFileView,
  type CaseLift,
  type ClipRequestStatus,
  type ProfileAtBan,
} from '@/lib/api'
import { textList } from '@/lib/caseSnapshot'
import { formatDay } from '@/lib/format'
import { reasonsFor } from '@/lib/moderationActions'
import { followLink } from '@/lib/router'
import { cn } from '@/lib/utils'

/**
 * One case file, at `/cases/:id`.
 *
 * Three things sit on this page and each is a different kind of claim. The **written reason** is
 * the moderator's own account, rendered as Markdown with raw HTML dropped and images resolving
 * only to evidence attached here (evidence design §17). The **evidence** is what they uploaded.
 * The **profile snapshot** is Modbot's copy of the person as they were, and it is labelled with
 * the date it was taken and how old the profile already was then -- a bio from six hours before
 * the ban and a bio from the minute of it are not the same claim, and a page that showed both
 * the same way would be inventing the difference away.
 */
// Every control on this page is drawn from what the server said about this case file --
// `canEdit`, `canAttach`, `canViewEvidence` -- rather than from the signed-in account's flags.
// Editing is open to the author as well as to anyone who may ban, which is a fact about the row
// and not about the person, and a browser-side guess at it would be wrong for exactly the
// moderator whose own write-up it is.
export function CaseFile({
  caseId,
  onOpenSubject,
  onBack,
}: {
  caseId: string
  onOpenSubject: (id: string) => void
  /** The page's way back to the ban list. Left out in the popup, whose header has its own. */
  onBack?: () => void
}) {
  const [view, setView] = useState<CaseFileView | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [editing, setEditing] = useState(false)
  const [images, setImages] = useState<ReadonlyMap<string, string>>(new Map())

  const load = useCallback(
    () =>
      api
        .caseFile(caseId)
        .then((next) => {
          setView(next)
          setError(null)
        })
        .catch((e: unknown) =>
          setError(
            e instanceof ApiError && e.status === 403
              ? 'You do not have permission to read case files.'
              : e instanceof ApiError && e.status === 404
                ? 'There is no case file with that link.'
                : 'Could not load this case file.',
          ),
        ),
    [caseId],
  )

  // And again when the live stream says a report or its evidence changed.
  const live = useLiveVersion(changesCases)

  useEffect(() => {
    void load()
  }, [load, live])

  const noteImage = useCallback(
    (hash: string, url: string) => setImages((previous) => new Map(previous).set(hash, url)),
    [],
  )

  if (error) {
    return (
      <Card>
        <EmptyRow tone="danger" onTryAgain={load}>{error}</EmptyRow>
        {onBack && (
          <CardFooter>
            <Button variant="outline" size="xs" onClick={onBack}>
              Back to bans
            </Button>
          </CardFooter>
        )}
      </Card>
    )
  }

  if (!view) {
    return (
      <Card>
        <EmptyRow tone="loading" />
      </Card>
    )
  }

  return (
    <div className="flex w-full max-w-4xl flex-col gap-3">
      <PanelGrid className="grid-cols-1">
        <Header view={view} onOpenSubject={onOpenSubject} onBack={onBack} />

        {view.withdrawn && (
          <Card>
            <CardHeader className="bg-warn/10">
              <div className="flex items-center gap-2 font-medium">
                <span aria-hidden className="size-2 shrink-0 bg-warn" />
                This case file has been withdrawn.
              </div>
            </CardHeader>
            <CardContent className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
              {view.withdrawnByUsername ?? 'Somebody'} withdrew it
              {view.withdrawnAt && (
                <>
                  {' on '}
                  <span className="font-mono">{formatDay(view.withdrawnAt)}</span>
                </>
              )}
              : {view.withdrawnNote}
            </CardContent>
          </Card>
        )}

        <Section
          title="Why they were banned"
          action={
            view.canEdit &&
            !editing && (
              <Button variant="outline" size="xs" onClick={() => setEditing(true)}>
                Edit
              </Button>
            )
          }
        >
          {editing ? (
            <EditReport view={view} onDone={() => { setEditing(false); void load() }} onCancel={() => setEditing(false)} />
          ) : (
            <>
              {view.reasons.length > 0 && (
                <div className="flex flex-wrap items-center gap-1.5">
                  {view.reasons.map((reason) => (
                    <Badge key={reason.id} variant={reason.isActive ? 'default' : 'secondary'} title={reason.isActive ? undefined : 'Switched off'}>
                      {reason.label}
                    </Badge>
                  ))}
                </div>
              )}

              {view.writtenReason ? (
                <Markdown text={view.writtenReason} images={images} className="mt-2" />
              ) : (
                <p className="mt-2 text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
                  No written reason was given.
                </p>
              )}

              <p className="mt-3 text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
                Written by {view.authorUsername} on <span className="font-mono">{formatDay(view.createdAt)}</span>
                {view.updatedByUsername && view.updatedAt !== view.createdAt && (
                  <> · last edited by {view.updatedByUsername} <Ago iso={view.updatedAt} now={view.now} /></>
                )}
                .
              </p>
            </>
          )}
        </Section>

        {view.lifted && <Lifted lift={view.lifted} />}

        <Section title="Evidence" flush>
          {view.canViewEvidence && view.evidence ? (
            <EvidenceGallery
              caseId={view.id}
              items={view.evidence}
              delivery={view.evidenceDelivery}
              canAttach={view.canAttach}
              canDestroy={view.canDestroyEvidence}
              clips={view.clips ?? []}
              onChanged={() => void load()}
              onImageReady={noteImage}
            />
          ) : (
            <EmptyRow tone="danger" onTryAgain={null}>You do not have permission to view evidence.</EmptyRow>
          )}
        </Section>

        <Snapshot view={view} onCaptured={setView} />
      </PanelGrid>

      {view.canEdit && !view.withdrawn && <Withdraw view={view} onWithdrawn={setView} />}
    </div>
  )
}

function Header({
  view,
  onOpenSubject,
  onBack,
}: {
  view: CaseFileView
  onOpenSubject: (id: string) => void
  onBack?: () => void
}) {
  return (
    <Card>
      <CardHeader>
        {/* The id gives way first and is cut short on a phone; the popup the name opens writes it out. */}
        <CardTitle className="flex min-w-0 flex-1 items-baseline gap-x-2">
          <SubjectLink id={view.userId} name={view.displayName} onOpen={onOpenSubject} />
          {view.displayName && (
            <span className="min-w-0 flex-1 truncate font-mono font-normal text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
              {view.userId}
            </span>
          )}
        </CardTitle>
        {onBack && (
          <CardAction>
            <Button variant="outline" size="xs" onClick={onBack}>
              Back to bans
            </Button>
          </CardAction>
        )}
      </CardHeader>
      <CardContent className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
        {view.bannedAt ? <>Banned <span className="font-mono">{formatDay(view.bannedAt)}</span></> : <>No ban time recorded</>}
        {view.bannedBy && (
          <>
            {' '}by{' '}
            <SubjectLink id={view.bannedBy.id} name={view.bannedBy.name} onOpen={onOpenSubject} />
          </>
        )}
        {/* The ban's own entry in the audit log, opened at that row. VRChat's id for it is kept as
            text only where Modbot never recorded the ban as a fact, so there is no row to open. */}
        {view.banFactId !== null ? (
          <>
            {' · '}
            <a
              href={`/audit?fact=${view.banFactId}`}
              onClick={followLink(`/audit?fact=${view.banFactId}`)}
              className="text-link underline-offset-2 hover:underline"
            >
              Audit log entry
            </a>
          </>
        ) : (
          view.auditEntryId && (
            <>
              {' · audit entry '}
              <span className="font-mono">{view.auditEntryId}</span>
            </>
          )
        )}
        {view.clipStatus && <ClipStatusBadge clip={view.clipStatus} />}
      </CardContent>
    </Card>
  )
}

const clipBadgeVariant = {
  Asked: 'info',
  Attached: 'ok',
  ClipsOff: 'outline',
  NotInInstance: 'outline',
} as const

/** How the clip asked for with the ban went. An attached clip scrolls to its place in the evidence below. */
function ClipStatusBadge({ clip }: { clip: ClipRequestStatus }) {
  const variant = clipBadgeVariant[clip.status as keyof typeof clipBadgeVariant] ?? 'warn'
  const words = clip.detail ? `${clip.label} · ${clip.detail}` : clip.label
  return (
    <div className="mt-2">
      {clip.hash ? (
        <Badge variant={variant} asChild>
          <a
            href={`#evidence-${clip.hash}`}
            onClick={(event) => {
              event.preventDefault()
              document.getElementById(`evidence-${clip.hash}`)?.scrollIntoView({ behavior: 'smooth', block: 'center' })
            }}
          >
            {clip.label}
          </a>
        </Badge>
      ) : (
        <Badge variant={variant}>{words}</Badge>
      )}
    </div>
  )
}

/**
 * Why the ban was lifted, beside why it was imposed (M4 §9): the unban's reasons, its note, who
 * pressed it and when. Both stand; the lift is added to the case file, never written over it.
 */
function Lifted({ lift }: { lift: CaseLift }) {
  return (
    <Section
      title="Why the ban was lifted"
      action={
        lift.unbanFactId !== null && (
          <a
            href={`/audit?fact=${lift.unbanFactId}`}
            onClick={followLink(`/audit?fact=${lift.unbanFactId}`)}
            className="text-link underline-offset-2 hover:underline"
            style={{ fontSize: 'var(--text-small)' }}
          >
            Audit log entry
          </a>
        )
      }
    >
      {lift.reasons.length > 0 && (
        <div className="flex flex-wrap items-center gap-1.5">
          {lift.reasons.map((reason) => (
            <Badge key={reason.id} variant={reason.isActive ? 'default' : 'secondary'} title={reason.isActive ? undefined : 'Switched off'}>
              {reason.label}
            </Badge>
          ))}
        </div>
      )}

      {lift.note ? (
        <p className="whitespace-pre-wrap">{lift.note}</p>
      ) : (
        lift.reasons.length === 0 && (
          <p className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
            No reason was given.
          </p>
        )
      )}

      <p className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
        Lifted by {lift.byUsername ?? 'somebody'} on <span className="font-mono">{formatDay(lift.at)}</span>.
      </p>
    </Section>
  )
}

function Section({
  title,
  action,
  note,
  flush = false,
  children,
}: {
  title: string
  action?: React.ReactNode
  /** A line about the whole section, on a band of its own under the strip. */
  note?: React.ReactNode
  /** Runs the content to the panel's edges, for a grid or a list that draws its own lines. */
  flush?: boolean
  children: React.ReactNode
}) {
  return (
    <Card>
      <CardHeader>
        {/* The title wraps beside the action, down to a few words a line; any narrower and the
            action goes under it. */}
        <CardTitle className="min-w-[5em] flex-1">{title}</CardTitle>
        {action && <CardAction>{action}</CardAction>}
      </CardHeader>
      {note && (
        <div
          className="border-b-(length:--hairline) px-(--panel-pad) py-2 text-muted-foreground"
          style={{ fontSize: 'var(--text-small)' }}
        >
          {note}
        </div>
      )}
      {flush ? children : <CardContent className="flex flex-col gap-2">{children}</CardContent>}
    </Card>
  )
}

function EditReport({
  view,
  onDone,
  onCancel,
}: {
  view: CaseFileView
  onDone: () => void
  onCancel: () => void
}) {
  const [reasons, setReasons] = useState<BanReasonView[]>([])
  const [picked, setPicked] = useState<string[]>(view.reasons.map((r) => r.id))
  const [text, setText] = useState(view.writtenReason)
  const [saving, setSaving] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)

  useEffect(() => {
    api
      .banReasons()
      .then((list) => setReasons(reasonsFor(list.reasons, 'ban')))
      .catch(() => setProblem('Could not load the reason list.'))
  }, [])

  const save = () => {
    setSaving(true)
    setProblem(null)

    api
      .updateCaseFile(view.id, { reasonIds: picked, writtenReason: text })
      .then(() => onDone())
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not save the change.'))
      .finally(() => setSaving(false))
  }

  return (
    <div className="flex flex-col gap-3">
      <ReasonButtons reasons={reasons} picked={picked} onChange={setPicked} />
      <WrittenReasonBox reasons={reasons} picked={picked} value={text} onChange={setText} />

      <div className="flex flex-wrap items-center gap-2">
        <Button size="sm" onClick={save} disabled={saving || picked.length === 0}>
          {saving ? 'Saving…' : 'Save the case file'}
        </Button>
        <Button size="sm" variant="ghost" onClick={onCancel} disabled={saving}>
          Cancel
        </Button>
        {problem && (
          <span className="text-destructive" style={{ fontSize: 'var(--text-small)' }}>
            {problem}
          </span>
        )}
      </div>
    </div>
  )
}

/**
 * The person as they were, with the date on it.
 *
 * The banned person edits their name and clears their bio within the hour, which is exactly why
 * this is worth keeping — and exactly why it must never be read as current. So the date leads,
 * the age of the profile at capture follows it, and the one permitted recapture is offered only
 * when VRChat has actually answered with something newer.
 */
function Snapshot({ view, onCaptured }: { view: CaseFileView; onCaptured: (next: CaseFileView) => void }) {
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const snapshot = view.snapshot
  const profile = snapshot.profile
  const roleIds = textList(snapshot.membership?.roleIds)

  const captureAgain = () => {
    setBusy(true)
    setProblem(null)

    api
      .captureCaseFileAgain(view.id)
      .then(onCaptured)
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not capture the profile again.'))
      .finally(() => setBusy(false))
  }

  return (
    <>
      <Section
        title="The profile at the time"
        note={snapshot.explanation}
        action={
          snapshot.canCaptureAgain && (
            <>
              <span className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
                Once only.
              </span>
              <Button size="xs" variant="outline" onClick={captureAgain} disabled={busy}>
                {busy ? 'Capturing…' : 'Refresh and capture again'}
              </Button>
            </>
          )
        }
      >
        {/* First in the section, so the banner can run to its edges. */}
        {profile ? <ProfileBlock profile={profile} /> : null}

        {snapshot.banListEntry && (
          <p className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
            {snapshot.banListEntry.liftedAt ? (
              // Worded as the person popup words it, so one lifted ban reads the same in both.
              <>
                {snapshot.banListEntry.bannedAt ? (
                  <>
                    Banned <span className="font-mono">{formatDay(snapshot.banListEntry.bannedAt)}</span>, lifted
                  </>
                ) : (
                  'Ban lifted'
                )}{' '}
                <span className="font-mono">{formatDay(snapshot.banListEntry.liftedAt)}</span>
              </>
            ) : (
              <>
                On the group's ban list
                {snapshot.banListEntry.bannedAt && (
                  <>
                    {' since '}
                    <span className="font-mono">{formatDay(snapshot.banListEntry.bannedAt)}</span>
                  </>
                )}
              </>
            )}
            .
          </p>
        )}

        {problem && (
          <p className="text-destructive" style={{ fontSize: 'var(--text-small)' }}>
            {problem}
          </p>
        )}
      </Section>

      {snapshot.membership && (
        <Section title="Membership at the time">
          <div className="flex flex-col gap-1" style={{ fontSize: 'var(--text-small)' }}>
            <p className="text-muted-foreground">
              {snapshot.membership.isMember ? 'A member' : 'No longer a member'}
              {snapshot.membership.joinedAt && (
                <>
                  {', joined '}
                  <span className="font-mono">{formatDay(snapshot.membership.joinedAt)}</span>
                </>
              )}
              {snapshot.membership.membershipStatus ? ` · ${snapshot.membership.membershipStatus}` : ''}.
            </p>
            {roleIds.length > 0 && (
              <div className="flex flex-wrap gap-1">
                {roleIds.map((id) => (
                  <Badge key={id} variant="outline" className="font-mono">
                    {id}
                  </Badge>
                ))}
              </div>
            )}
            {snapshot.membership.managerNotes && (
              <p className="whitespace-pre-wrap break-words">{snapshot.membership.managerNotes}</p>
            )}
          </div>
        </Section>
      )}
    </>
  )
}

function ProfileBlock({ profile }: { profile: ProfileAtBan }) {
  const tags = textList(profile.tags)

  return (
    <div className="flex flex-col gap-2">
      {/* The pictures are fetched from VRChat's host as they were then, and may already be gone.
          That is the honest state: Modbot never copied the bytes. A snapshot written before the
          server chose a best picture has only the avatar thumbnail, so that is still read here. */}
      <ProfileHeader
        bannerUrl={profile.bannerUrl}
        pictureUrl={profile.profilePictureUrl || profile.avatarThumbnailUrl}
        name={profile.displayName}
        id={profile.userId}
        pronouns={profile.pronouns}
        tags={tags}
        lastPlatform={profile.lastPlatform}
        rank={profile.trustRank}
        representedGroup={profile.representedGroup}
        marks={
          profile.eighteenPlus?.verified ? (
            <Badge variant="ok" className="self-center">
              18+ verified
            </Badge>
          ) : null
        }
      />

      <div className="min-w-0" style={{ fontSize: 'var(--text-small)' }}>
        {profile.statusDescription && (
          <div className="mt-0.5 text-muted-foreground">“{profile.statusDescription}”</div>
        )}

        {/* User-authored text, rendered as text. Never as HTML, and never as Markdown either --
            it is a bio, not a document. */}
        {profile.bio && <p className="mt-2 whitespace-pre-wrap break-words">{profile.bio}</p>}

        {(profile.dateJoined || profile.ageVerificationStatus) && (
          <div className="mt-2 flex flex-wrap gap-x-6 gap-y-2">
            {profile.dateJoined && <Fact label="Joined VRChat" value={formatDay(profile.dateJoined)} mono />}
            {profile.ageVerificationStatus && <Fact label="VRChat showed" value={profile.ageVerificationStatus} mono />}
          </div>
        )}

        <OtherTags tags={tags} className="mt-2" />
      </div>
    </div>
  )
}

function Withdraw({ view, onWithdrawn }: { view: CaseFileView; onWithdrawn: (next: CaseFileView) => void }) {
  const [open, setOpen] = useState(false)
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)

  const submit = () => {
    setBusy(true)
    setProblem(null)

    api
      .withdrawCaseFile(view.id, note.trim())
      .then((next) => {
        onWithdrawn(next)
        setOpen(false)
      })
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not withdraw it.'))
      .finally(() => setBusy(false))
  }

  return (
    <div className={cn('flex flex-col gap-2', !open && 'items-start')}>
      {!open ? (
        <Button variant="ghost" size="xs" className="text-muted-foreground" onClick={() => setOpen(true)}>
          Withdraw this case file
        </Button>
      ) : (
        <Card style={{ fontSize: 'var(--text-small)' }}>
          <CardHeader>
            <CardTitle>Why are you withdrawing it?</CardTitle>
          </CardHeader>
          <CardContent>
            <p className="text-muted-foreground">
              It can no longer be edited after this.
            </p>
            <Textarea
              className="mt-2"
              rows={3}
              value={note}
              maxLength={2000}
              onChange={(e) => setNote(e.target.value)}
              placeholder="Wrong person; the display name matched somebody else."
            />
          </CardContent>
          <CardFooter className="flex-wrap gap-2">
            <Button size="xs" variant="destructive" onClick={submit} disabled={busy || note.trim().length === 0}>
              {busy ? 'Withdrawing…' : 'Withdraw'}
            </Button>
            <Button size="xs" variant="ghost" onClick={() => setOpen(false)} disabled={busy}>
              Cancel
            </Button>
            {problem && <span className="text-destructive">{problem}</span>}
          </CardFooter>
        </Card>
      )}
    </div>
  )
}
