import { useEffect, useRef, useState } from 'react'
import { Button } from '@/components/ui/button'
import { Card, CardHeader, CardTitle } from '@/components/ui/card'
import { Notice } from '@/components/ui/notice'
import { api, type CaptchaPageView } from '@/lib/api'
import {
  ASK_STAFF,
  SCRIPT_FAILED,
  WIDGET_FAILED,
  WRONG_LINK,
  failureFor,
  mayResetByItself,
  requestFailure,
  ticketFromHash,
  type CaptchaFailure,
} from '@/lib/captchaPage'
import { Brand } from './setup/WizardChrome'

interface Turnstile {
  render: (
    container: HTMLElement,
    options: {
      sitekey: string
      size: 'flexible' | 'compact'
      callback: (token: string) => void
      'error-callback': () => boolean
      'expired-callback': () => void
    },
  ) => string
  reset: (widget: string) => void
  remove: (widget: string) => void
}

declare global {
  interface Window {
    turnstile?: Turnstile
  }
}

/** Cloudflare's own address, which Turnstile has to be loaded from: never copied or passed on. */
const TURNSTILE_SCRIPT = 'https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit'

let turnstileLoading: Promise<Turnstile> | null = null

/** Adds Turnstile's script to the page, the first time this page asks for it and no other. */
function loadTurnstile(): Promise<Turnstile> {
  turnstileLoading ??= new Promise<Turnstile>((resolve, reject) => {
    const script = document.createElement('script')

    // Taken out again, so a later link on the same tab can try once more.
    const fail = () => {
      script.remove()
      turnstileLoading = null
      reject(new Error('Turnstile did not load.'))
    }

    script.src = TURNSTILE_SCRIPT
    script.async = true
    script.onload = () => (window.turnstile ? resolve(window.turnstile) : fail())
    script.onerror = fail
    document.head.appendChild(script)
  })

  return turnstileLoading
}

/**
 * The join gate's captcha page, for somebody with no Modbot account who followed their own link
 * from Discord. The ticket after the `#` says who they are.
 */
export function VerifyCaptcha() {
  const [hash, setHash] = useState(() => window.location.hash)

  // A newer link opened in the same tab changes only what is after the `#`.
  useEffect(() => {
    const read = () => setHash(window.location.hash)
    window.addEventListener('hashchange', read)
    return () => window.removeEventListener('hashchange', read)
  }, [])

  const ticket = ticketFromHash(hash)

  // The key starts the page afresh for another ticket.
  return <ForTicket key={ticket ?? ''} ticket={ticket} />
}

function ForTicket({ ticket }: { ticket: string | null }) {
  const [view, setView] = useState<CaptchaPageView | null>(null)
  const [done, setDone] = useState(false)
  const [failure, setFailure] = useState<CaptchaFailure | null>(ticket ? null : WRONG_LINK)
  // Off once this link can do nothing more.
  const [widgetWanted, setWidgetWanted] = useState(true)
  // On while the widget waits for the member to start it again.
  const [waiting, setWaiting] = useState(false)
  const box = useRef<HTMLDivElement>(null)
  // Resets without the member since the last click, and the reset the member's click makes.
  const resetsInARow = useRef(0)
  const resetWidget = useRef<(() => void) | null>(null)

  const tryAgain = () => {
    resetsInARow.current = 0
    setWaiting(false)
    setFailure(null)
    resetWidget.current?.()
  }

  useEffect(() => {
    if (!ticket) return
    let live = true

    api.captchaTicket(ticket).then(
      (found) => {
        if (!live) return
        setView(found)
        setDone(found.state === 'done')
        setFailure(failureFor(found.state))
      },
      (e: unknown) => live && setFailure(requestFailure(e)),
    )

    return () => {
      live = false
    }
  }, [ticket])

  const siteKey = ticket && widgetWanted && view?.state === 'open' ? view.siteKey : null

  useEffect(() => {
    if (!ticket || !siteKey) return

    let live = true
    let widget: string | undefined

    loadTurnstile().then(
      (turnstile) => {
        if (!live || !box.current) return

        // A token works once, and for five minutes: the widget is reset for another.
        const reset = () => {
          if (live && widget !== undefined) turnstile.reset(widget)
        }

        // Only a couple of times without the member: after that the member starts it again.
        const again = () => {
          if (!live) return

          if (mayResetByItself(resetsInARow.current)) {
            resetsInARow.current += 1
            reset()
          } else {
            setWaiting(true)
          }
        }

        resetWidget.current = reset

        try {
          widget = turnstile.render(box.current, {
            sitekey: siteKey,
            // The full-width widget is never narrower than 300 pixels, which a small phone has not got.
            size: box.current.clientWidth < 300 ? 'compact' : 'flexible',
            callback: (token) => {
              setFailure(null)
              setWaiting(false)

              api.captchaAnswer(ticket, token).then(
                (answer) => {
                  if (!live) return
                  setFailure(failureFor(answer.state))

                  if (answer.state === 'try-again') {
                    again()
                    return
                  }

                  setDone(answer.state === 'done')
                  setWidgetWanted(false)
                },
                (e: unknown) => {
                  if (!live) return
                  setFailure(requestFailure(e))
                  // Never sent again by itself: the member starts it when ready.
                  setWaiting(true)
                },
              )
            },
            'error-callback': () => {
              setFailure(WIDGET_FAILED)
              return true
            },
            'expired-callback': again,
          })
        } catch {
          if (live) setFailure(WIDGET_FAILED)
        }
      },
      () => live && setFailure(SCRIPT_FAILED),
    )

    return () => {
      live = false
      resetWidget.current = null
      if (widget !== undefined) window.turnstile?.remove(widget)
    }
  }, [ticket, siteKey])

  return (
    <div className="grid min-h-dvh place-items-center bg-background p-2 sm:p-6">
      <div className="w-full min-w-0 max-w-[420px]">
        <Brand />
        <Card>
          <CardHeader>
            <CardTitle>
              <h1>Captcha</h1>
            </CardTitle>
          </CardHeader>
          <div className="space-y-3 px-2 py-(--panel-pad) text-center break-words">
            {view?.serverName && <div className="font-medium">{view.serverName}</div>}
            {view?.discordUsername && <div className="text-muted-foreground">{view.discordUsername}</div>}
            {siteKey && <div ref={box} />}
            {done && <Notice tone="ok" title="Done" />}
            {failure && (
              <div role="alert" className="space-y-1">
                <p className="m-0 text-destructive" style={{ fontSize: 'var(--text-small)' }}>
                  {failure.text}
                </p>
                {failure.askStaff && <p className="m-0">{ASK_STAFF}</p>}
              </div>
            )}
            {waiting && siteKey && <Button onClick={tryAgain}>Try again</Button>}
            {!view && !failure && <div className="text-muted-foreground">Loading…</div>}
          </div>
        </Card>
      </div>
    </div>
  )
}
