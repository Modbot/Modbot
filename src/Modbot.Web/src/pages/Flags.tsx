import { useCallback, useEffect, useState } from 'react'
import { changesFlags } from '@/lib/liveRules'
import { useLiveVersion } from '@/lib/useLiveVersion'
import { DiscordPersonLink, SubjectLink } from '@/components/facts'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { ConfirmDialog } from '@/components/ConfirmDialog'
import { EarlierTexts, EditedMark } from '@/components/EarlierTexts'
import { EmptyRow } from '@/components/PanelGrid'
import { SwitchBank } from '@/components/ui/switch-bank'
import {
  moderationApi,
  PROPOSED_ACTION_LABELS,
  targetLabel,
  UNKNOWN_LANGUAGE,
  type FlagLanguageCount,
  type ModerationFlag,
} from '@/lib/autoMod'
import { ApiError, type CurrentUser } from '@/lib/api'
import { ago, lengthOfTime } from '@/lib/format'
import { can } from '@/lib/permissions'
import { followLink } from '@/lib/router'

/**
 * What AutoMod rules flagged (AI moderation design §5). Seeing needs ViewProfile; the Dismiss,
 * Review and Ask AI buttons need ReviewTickets, and a dismissal is permanent for that rule and
 * that person. The AI's opinion is advice: it sits beside the words and does nothing by itself.
 */
export function Flags({
  me,
  onOpenSubject,
  onOpenCount,
}: {
  me: CurrentUser
  onOpenSubject: (id: string) => void
  /** Every open flag, whatever the page is filtered to: the count beside Flags in the sidebar. */
  onOpenCount?: (open: number) => void
}) {
  const [state, setState] = useState<'open' | 'dismissed' | 'confirmed'>('open')
  const [language, setLanguage] = useState<string | null>(null)
  const [flags, setFlags] = useState<ModerationFlag[] | null>(null)
  const [languages, setLanguages] = useState<FlagLanguageCount[]>([])
  const [aiOpinionAvailable, setAiOpinionAvailable] = useState(false)
  const [open, setOpen] = useState(0)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState<string | null>(null)
  const [problem, setProblem] = useState<string | null>(null)
  const [dismissing, setDismissing] = useState<ModerationFlag | null>(null)

  const mayDismiss = can(me, 'ReviewTickets')

  const load = useCallback(() => {
    return moderationApi
      .flags(state, language)
      .then((r) => {
        setFlags(r.flags)
        setLanguages(r.languages)
        setAiOpinionAvailable(r.aiOpinionAvailable)
        setOpen(r.open)
        onOpenCount?.(r.open)
        setError(null)
      })
      .catch((e: unknown) =>
        setError(
          e instanceof ApiError && e.status === 403
            ? 'You do not have permission to see flags.'
            : 'Could not load the flags.',
        ),
      )
  }, [state, language, onOpenCount])

  // And again when the live stream says a rule raised or settled a flag.
  const live = useLiveVersion(changesFlags)

  useEffect(() => {
    load()
  }, [load, live])

  const act = (id: string, work: () => Promise<unknown>, fallback: string) => {
    setBusy(id)
    setProblem(null)
    work()
      .then(load)
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : fallback))
      .finally(() => setBusy(null))
  }

  if (error) {
    return (
      <Card>
        <EmptyRow tone="danger" onTryAgain={load}>{error}</EmptyRow>
      </Card>
    )
  }

  const now = new Date().toISOString()

  return (
    <div className="flex flex-col gap-3">
      <SwitchBank
        value={state}
        onChange={setState}
        options={[
          {
            value: 'open',
            label:
              open > 0 ? (
                <>
                  Open <span className="font-mono">{open}</span>
                </>
              ) : (
                'Open'
              ),
          },
          { value: 'dismissed', label: 'Dismissed' },
          { value: 'confirmed', label: 'Confirmed' },
        ]}
      />
      {languages.length > 1 && (
        <SwitchBank
          value={language ?? ''}
          onChange={(next) => setLanguage(next === '' ? null : next)}
          options={[
            { value: '', label: 'All languages' },
            ...languages.map((l) => ({
              value: l.language ?? UNKNOWN_LANGUAGE,
              label: (
                <>
                  {l.label} <span className="font-mono">{l.flags}</span>
                </>
              ),
            })),
          ]}
        />
      )}
      {problem && <div className="text-destructive">{problem}</div>}
      <Card>
        {!flags ? (
          <EmptyRow tone="loading" />
        ) : flags.length === 0 ? (
          <EmptyRow>No flags</EmptyRow>
        ) : (
          <ul className="flex flex-col divide-y-(--hairline) divide-border">
            {flags.map((flag) => (
              <li
                key={flag.id}
                className="flex flex-wrap items-start gap-x-4 gap-y-1 px-(--panel-pad) py-2"
                style={{ fontSize: 'var(--text-small)' }}
              >
                <div className="min-w-64 flex-1">
                  <div className="flex flex-wrap items-center gap-2">
                    {flag.subjectPlatform === 'vrchat' ? (
                      <SubjectLink id={flag.subjectId} name={flag.subjectName} onOpen={onOpenSubject} />
                    ) : (
                      <DiscordPersonLink id={flag.subjectId} name={flag.subjectName} />
                    )}
                    <Badge variant="outline">
                      {flag.subjectPlatform === 'discord' ? 'Discord' : 'VRChat'}
                    </Badge>
                    <Badge variant="outline">{targetLabel(flag.target)}</Badge>
                    <Badge variant="outline">{flag.languageLabel}</Badge>
                    {flag.picture && <Badge variant="outline">Picture</Badge>}
                    <span className="font-medium">{flag.ruleName}</span>
                    {flag.messageDeleted && <Badge variant="destructive">Message deleted</Badge>}
                    {flag.timedOutMinutes && (
                      <Badge variant="destructive">Timed out {lengthOfTime(flag.timedOutMinutes)}</Badge>
                    )}
                    {flag.groupBanned && <Badge variant="destructive">Banned from the group</Badge>}
                    {flag.groupRemoved && <Badge variant="destructive">Removed from the group</Badge>}
                    {flag.exempt && <Badge variant="secondary">Exempt</Badge>}
                    {flag.trial && (
                      <Badge variant="secondary">
                        {[
                          'Trial',
                          flag.wouldDeleteMessage ? 'would delete' : null,
                          flag.wouldTimeOutMinutes ? `would time out ${lengthOfTime(flag.wouldTimeOutMinutes)}` : null,
                          flag.wouldGroupBan ? 'would ban from the group' : null,
                          flag.wouldGroupRemove ? 'would remove from the group' : null,
                        ]
                          .filter(Boolean)
                          .join(' · ')}
                      </Badge>
                    )}
                    {flag.reviewId &&
                      (mayDismiss ? (
                        <a
                          href={`/reviews?review=${encodeURIComponent(flag.reviewId)}`}
                          onClick={followLink(`/reviews?review=${encodeURIComponent(flag.reviewId)}`)}
                          className="rounded-sm focus-visible:outline-2 focus-visible:outline-ring"
                        >
                          <Badge variant="secondary" className="hover:underline">
                            In review
                          </Badge>
                        </a>
                      ) : (
                        <Badge variant="secondary">In review</Badge>
                      ))}
                  </div>
                  {flag.context && flag.context.length > 0 && (
                    <ul className="mt-1 flex flex-col text-muted-foreground">
                      {flag.context.map((m) => (
                        <li key={m.messageId}>
                          <div className="flex items-center gap-2">
                            <span className="truncate">
                              {m.author}: {m.text}
                            </span>
                            <EditedMark earlier={m.earlier} />
                          </div>
                          <EarlierTexts earlier={m.earlier} />
                        </li>
                      ))}
                    </ul>
                  )}
                  <div className="mt-1">
                    {flag.picture ? (
                      flag.pictureUrl ? (
                        <a
                          href={flag.pictureUrl}
                          target="_blank"
                          rel="noreferrer noopener"
                          className="underline"
                        >
                          {flag.picture}
                        </a>
                      ) : (
                        flag.picture
                      )
                    ) : (
                      `“${flag.matched}”`
                    )}
                    {flag.ruleKind === 'termList' && (
                      <span className="ml-2 font-mono text-muted-foreground">{flag.term}</span>
                    )}
                    {flag.earlier.length > 0 && (
                      <span className="ml-2 align-middle">
                        <EditedMark earlier={flag.earlier} />
                      </span>
                    )}
                  </div>
                  <EarlierTexts earlier={flag.earlier} />
                  {flag.reason && <div className="mt-0.5 text-muted-foreground">{flag.reason}</div>}
                  {flag.aiOpinion && (
                    <div className="mt-0.5 flex flex-wrap items-center gap-2">
                      <Badge variant="outline">AI: {flag.aiOpinion === 'keep' ? 'Keep' : 'Dismiss'}</Badge>
                      {flag.aiProposedAction && flag.aiProposedAction !== 'none' && (
                        <Badge variant="outline">Proposed: {PROPOSED_ACTION_LABELS[flag.aiProposedAction]}</Badge>
                      )}
                      <span className="text-muted-foreground">{flag.aiOpinionReason}</span>
                    </div>
                  )}
                  {flag.ruleText && (
                    <div className="mt-0.5 break-words text-muted-foreground">
                      {flag.ruleName} v{flag.ruleVersion}: {flag.ruleText}
                    </div>
                  )}
                  <div className="mt-0.5 text-muted-foreground">
                    {ago(flag.flaggedAt, now)}
                    {flag.state === 'dismissed' &&
                      ` · Dismissed by ${flag.dismissedBy ?? 'someone'} ${ago(flag.dismissedAt, now)}`}
                    {flag.state === 'confirmed' &&
                      ` · Confirmed by ${flag.confirmedBy ?? 'someone'} ${ago(flag.confirmedAt, now)}`}
                    {flag.callId && (
                      <>
                        {' · '}
                        <a className="underline" href={`/settings#ai/calls/${flag.callId}`}>
                          AI call
                        </a>
                      </>
                    )}
                  </div>
                </div>
                {mayDismiss && flag.state === 'open' && (
                  <div className="flex items-center gap-2">
                    {aiOpinionAvailable && (
                      <Button
                        size="xs"
                        variant="outline"
                        disabled={busy !== null}
                        onClick={() =>
                          act(flag.id, () => moderationApi.askAiAboutFlag(flag.id), 'Could not ask the AI.')
                        }
                      >
                        {busy === flag.id ? 'Asking…' : 'Ask AI'}
                      </Button>
                    )}
                    {!flag.reviewId && (
                      <Button
                        size="xs"
                        variant="outline"
                        disabled={busy !== null}
                        onClick={() =>
                          act(
                            flag.id,
                            () => moderationApi.openFlagReview(flag.id),
                            'Could not open a review.',
                          )
                        }
                      >
                        {busy === flag.id ? 'Working…' : 'Open a review'}
                      </Button>
                    )}
                    <Button
                      size="xs"
                      variant="outline"
                      disabled={busy !== null}
                      onClick={() => setDismissing(flag)}
                    >
                      Dismiss
                    </Button>
                  </div>
                )}
              </li>
            ))}
          </ul>
        )}
      </Card>

      {/* A dismissal is permanent for that rule and that person, so it is confirmed first. */}
      <ConfirmDialog
        open={dismissing !== null}
        onOpenChange={(next) => !next && setDismissing(null)}
        title={`Dismiss the flag on ${dismissing?.subjectName ?? dismissing?.subjectId ?? ''}?`}
        subtitle={dismissing?.ruleName}
        action="Dismiss"
        failed="Could not dismiss the flag."
        onConfirm={() => (dismissing ? moderationApi.dismissFlag(dismissing.id) : Promise.resolve())}
        onDone={load}
      />
    </div>
  )
}
