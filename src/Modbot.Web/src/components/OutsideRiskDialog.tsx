import { useEffect, useState } from 'react'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogFoot } from '@/components/ui/dialog'
import { Outcome } from '@/components/settings/fields'
import { api, ApiError, setOutsideRiskAsker, type CurrentUser, type OutsideRisk } from '@/lib/api'

/**
 * The outside access warning (outside exposure plan, Part 2). The wording is the owner's, word for
 * word; it is the only explanatory text this screen may carry. `covers` names the features that
 * are on or being turned on, one per line.
 *
 * Accepting is Administrators only on the server; anyone else gets the server's refusal under the
 * buttons and nothing changes.
 */
export function OutsideRiskDialog({
  open,
  covers,
  accept,
  onCancel,
  onAccepted,
}: {
  open: boolean
  covers: string[]
  accept: () => Promise<unknown>
  onCancel: () => void
  onAccepted: () => void
}) {
  return (
    <Dialog open={open} onOpenChange={(next) => !next && onCancel()}>
      {/* Mounted only while open, so each opening starts with no leftover error. */}
      {open && <OutsideRiskBody covers={covers} accept={accept} onCancel={onCancel} onAccepted={onAccepted} />}
    </Dialog>
  )
}

function OutsideRiskBody({
  covers,
  accept,
  onCancel,
  onAccepted,
}: {
  covers: string[]
  accept: () => Promise<unknown>
  onCancel: () => void
  onAccepted: () => void
}) {
  const [sending, setSending] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)

  const send = () => {
    setSending(true)
    setProblem(null)
    accept()
      .then(() => onAccepted())
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not accept.'))
      .finally(() => setSending(false))
  }

  return (
    <DialogContent
      title="Open Modbot to the internet?"
      className="max-w-[520px]"
      foot={
        <DialogFoot>
          <Button size="sm" variant="outline" onClick={onCancel} disabled={sending}>
            Cancel
          </Button>
          <Button size="sm" variant="destructive" onClick={send} disabled={sending}>
            {sending ? 'Sending…' : 'I understand the risk and accept'}
          </Button>
        </DialogFoot>
      }
    >
      <div className="space-y-3 text-sm">
        <p>Turning this on lets anyone on the internet reach part of Modbot, not only signed-in staff.</p>
        <ul className="list-disc space-y-2 pl-5">
          <li>
            Anyone who finds the address can flood it with requests and slow it down or knock it offline. Modbot
            limits how fast one visitor can ask, but it cannot stop a big flood.
          </li>
          <li>
            The address can be seen. Links in Discord messages, emails and calendars show it, so treat it as
            public. If Modbot runs on your own computer or home network, your home address can be found from it.
          </li>
        </ul>
        <div>
          <p>This covers:</p>
          {covers.map((name) => (
            <p key={name}>{name}</p>
          ))}
        </div>
        <p>You can take this back at any time. Taking it back turns all of these off again.</p>
        {problem ? <Outcome tone="problem">{problem}</Outcome> : null}
      </div>
    </DialogContent>
  )
}

type Asking = { covers: string[]; accept: () => Promise<unknown>; done: (accepted: boolean) => void }

/** Told when the warning is accepted anywhere, so the bar in Settings goes without a reload. */
const acceptedListeners = new Set<() => void>()

function tellAccepted() {
  acceptedListeners.forEach((listener) => listener())
}

/**
 * Mounted once at the root. Every request the server refuses for want of the warning (lib/api.ts,
 * `request`) asks through it, so each warned switch opens the warning and carries on once accepted.
 * Refusals that arrive while the warning is already open share that one answer.
 */
export function OutsideRiskHost() {
  const [asking, setAsking] = useState<Asking | null>(null)

  useEffect(() => {
    let pending: Promise<boolean> | null = null

    setOutsideRiskAsker((features, accept) => {
      pending ??= (async () => {
        // The setup wizard has no account to read the warning with yet; it names only its own feature.
        const on = await api
          .outsideRisk()
          .then((risk) => risk.on)
          .catch(() => [] as string[])
        const covers = [...on, ...features.filter((name) => !on.includes(name))]

        return new Promise<boolean>((resolve) => setAsking({ covers, accept, done: resolve }))
      })().finally(() => {
        pending = null
      })
      return pending
    })
    return () => setOutsideRiskAsker(null)
  }, [])

  const close = (accepted: boolean) => {
    asking?.done(accepted)
    setAsking(null)
    if (accepted) tellAccepted()
  }

  return (
    <OutsideRiskDialog
      open={asking !== null}
      covers={asking?.covers ?? []}
      accept={asking?.accept ?? (() => Promise.resolve())}
      onCancel={() => close(false)}
      onAccepted={() => close(true)}
    />
  )
}

/**
 * "Outside access: not yet accepted" at the top of Settings while a warned feature is on and the
 * warning is not accepted. It opens the warning. Hidden from anyone who cannot read it.
 *
 * The first time an Administrator opens Settings with a warned feature on and the warning not
 * accepted (the upgrade case), the warning opens by itself, once per account.
 */
export function OutsideRiskBar({ me }: { me: CurrentUser }) {
  const [risk, setRisk] = useState<OutsideRisk | null>(null)
  const [open, setOpen] = useState(false)
  const admin = me.permissionNames.includes('Administrator')

  useEffect(() => {
    let live = true
    const load = (first: boolean) =>
      api
        .outsideRisk()
        .then((next) => {
          if (!live) return
          setRisk(next)
          if (first && admin && !next.accepted && next.on.length > 0 && !shownBefore(me.id)) setOpen(true)
        })
        .catch(() => live && setRisk(null))

    load(true)
    const reload = () => void load(false)
    acceptedListeners.add(reload)
    return () => {
      live = false
      acceptedListeners.delete(reload)
    }
  }, [admin, me.id])

  if (risk === null || risk.accepted || risk.on.length === 0) return null

  return (
    <>
      <button
        type="button"
        onClick={() => setOpen(true)}
        className="w-full rounded-md border border-destructive/40 bg-destructive/10 px-3 py-2 text-left text-sm text-destructive"
      >
        Outside access: not yet accepted
      </button>
      <OutsideRiskDialog
        open={open}
        covers={risk.on}
        accept={() => api.setOutsideRisk(true).then(setRisk)}
        onCancel={() => setOpen(false)}
        onAccepted={() => {
          setOpen(false)
          tellAccepted()
        }}
      />
    </>
  )
}

/**
 * Whether the warning has opened by itself for this account before, and marks it as opened.
 * Bump the trailing number to open it once more for everyone.
 */
function shownBefore(userId: string): boolean {
  const key = `modbot.outsideRisk.shown.${userId}.1`
  try {
    if (localStorage.getItem(key) !== null) return true
    localStorage.setItem(key, '1')
  } catch {
    // No storage (private window): open it each time rather than never.
  }
  return false
}
