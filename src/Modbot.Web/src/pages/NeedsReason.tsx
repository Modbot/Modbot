import { useEffect, useState } from 'react'
import { changesBans } from '@/lib/liveRules'
import { useLiveVersion } from '@/lib/useLiveVersion'
import { Button } from '@/components/ui/button'
import { Card, CardHeader, CardTitle } from '@/components/ui/card'
import { Dialog, DialogContent } from '@/components/ui/dialog'
import { EmptyRow } from '@/components/PanelGrid'
import { Table, Td, Th, Tr } from '@/components/ui/data-table'
import { WriteCaseFile } from '@/components/CaseFileForm'
import { SubjectLink } from '@/components/facts'
import { api, ApiError, type BanReasonView, type CopiedBanNeedingReason, type CurrentUser, type NeedsReasonList } from '@/lib/api'
import { formatDay } from '@/lib/format'
import { reasonsFor } from '@/lib/moderationActions'
import { can } from '@/lib/permissions'

/**
 * Bans the ban sync copied from Discord into the group. Nobody picked a reason from the list for
 * them, so none has a case file. A reason button on a row writes the case file and opens it; a
 * reason that needs words opens the write-up form with that reason already picked.
 */
export function NeedsReasonTab({
  me,
  onOpenSubject,
  onOpenCase,
}: {
  me: CurrentUser
  onOpenSubject: (id: string) => void
  onOpenCase: (caseId: string) => void
}) {
  const [list, setList] = useState<NeedsReasonList | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [reasons, setReasons] = useState<BanReasonView[]>([])
  const [tries, setTries] = useState(0)

  const live = useLiveVersion(changesBans)
  const canWrite = can(me, 'Ban')

  useEffect(() => {
    if (!canWrite) return
    api
      .banReasons()
      .then((next) => setReasons(reasonsFor(next.reasons, 'ban')))
      .catch(() => setReasons([]))
  }, [canWrite])

  useEffect(() => {
    let cancelled = false

    api
      .copiedBansNeedingReason()
      .then((next) => {
        if (cancelled) return
        setList(next)
        setError(null)
      })
      .catch((e: unknown) => {
        if (cancelled) return
        setError(
          e instanceof ApiError && e.status === 403
            ? 'You do not have permission to read moderation history.'
            : 'Could not load the list.',
        )
      })

    return () => {
      cancelled = true
    }
  }, [live, tries])

  if (error) {
    return (
      <Card>
        <EmptyRow
          tone="danger"
          onTryAgain={() => {
            setError(null)
            setTries((n) => n + 1)
          }}
        >
          {error}
        </EmptyRow>
      </Card>
    )
  }

  if (!list) {
    return (
      <Card>
        <EmptyRow tone="loading" />
      </Card>
    )
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>
          <span className="font-mono">{list.total}</span> {list.total === 1 ? 'ban' : 'bans'} need a reason
        </CardTitle>
      </CardHeader>

      {list.bans.length === 0 ? (
        <EmptyRow>Nothing needs a reason</EmptyRow>
      ) : (
        <Table
          head={
            <>
              <Th>Person</Th>
              <Th>Copied on</Th>
              <Th>Said in Discord</Th>
              {canWrite && <Th>Reason</Th>}
            </>
          }
        >
          {list.bans.map((ban) => (
            <NeedsReasonRow
              key={ban.factId}
              ban={ban}
              reasons={canWrite ? reasons : null}
              onOpenSubject={onOpenSubject}
              onOpenCase={onOpenCase}
            />
          ))}
        </Table>
      )}
    </Card>
  )
}

function NeedsReasonRow({
  ban,
  reasons,
  onOpenSubject,
  onOpenCase,
}: {
  ban: CopiedBanNeedingReason
  /** Null when the caller may not write a case file: the row then has no reason column. */
  reasons: BanReasonView[] | null
  onOpenSubject: (id: string) => void
  onOpenCase: (caseId: string) => void
}) {
  const [saving, setSaving] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const [existing, setExisting] = useState<string | null>(null)
  const [writing, setWriting] = useState<string | null>(null)

  const pick = (reason: BanReasonView) => {
    if (reason.needsWrittenReason) {
      setWriting(reason.id)
      return
    }

    setSaving(true)
    setProblem(null)
    setExisting(null)

    api
      .pickReasonForCopiedBan(ban.factId, { reasonIds: [reason.id], writtenReason: '' })
      .then((created) => onOpenCase(created.case.id))
      .catch((e: unknown) => {
        if (e instanceof ApiError && e.status === 409) {
          const detail = e.detail as { caseId?: string } | null
          if (detail?.caseId) setExisting(detail.caseId)
        }
        setProblem(e instanceof ApiError ? e.message : 'Could not write the case file.')
      })
      .finally(() => setSaving(false))
  }

  return (
    <Tr className="hover:bg-muted/40">
      <Td>
        <SubjectLink id={ban.userId} name={ban.displayName} onOpen={onOpenSubject} />
      </Td>
      <Td className="font-mono text-muted-foreground">{formatDay(ban.copiedAt)}</Td>
      <Td className="text-muted-foreground">{ban.discordReason ?? '—'}</Td>
      {reasons && (
        <Td>
          <div className="flex flex-wrap items-center gap-1.5">
            {reasons.map((reason) => (
              <span key={reason.id} title={reason.description} className="contents">
                <Button variant="outline" size="xs" disabled={saving} onClick={() => pick(reason)}>
                  {reason.label}
                </Button>
              </span>
            ))}
            {problem && (
              <span className="text-destructive" style={{ fontSize: 'var(--text-small)' }}>
                {problem}
              </span>
            )}
            {existing && (
              <Button variant="outline" size="xs" onClick={() => onOpenCase(existing)}>
                Open the one that exists
              </Button>
            )}
          </div>

          <Dialog open={writing !== null} onOpenChange={(open) => !open && setWriting(null)}>
            <DialogContent title="Write the case file" className="max-w-[640px]">
              {writing !== null && (
                <WriteCaseFile
                  ban={{ userId: ban.userId, displayName: ban.displayName, bannedAt: ban.copiedAt, auditEntryId: null }}
                  copiedFactId={ban.factId}
                  initialPicked={[writing]}
                  onCancel={() => setWriting(null)}
                  onWritten={(caseId) => {
                    setWriting(null)
                    onOpenCase(caseId)
                  }}
                />
              )}
            </DialogContent>
          </Dialog>
        </Td>
      )}
    </Tr>
  )
}
