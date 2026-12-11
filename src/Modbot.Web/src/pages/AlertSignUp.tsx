import { useCallback, useEffect, useState } from 'react'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { Switch } from '@/components/settings/fields'
import { ApiError, api, type AlertsPageStatus } from '@/lib/api'
import { Brand, ErrorText, IssuesFoot, WizardBody, WizardHeader } from './setup/WizardChrome'

/** What `?error=` from the sign-in redirect means, in the words the page shows. */
const SIGN_IN_ERRORS: Record<string, string> = {
  cancelled: 'Discord sign-in was cancelled.',
  'sign-in-expired': 'Discord sign-in expired. Try again.',
  discord: 'Discord sign-in failed.',
  'not-set-up': 'Alert sign-up is not set up.',
}

/** Read once, then taken out of the address so a refresh does not show it again. */
function takeSignInError(): string | null {
  const params = new URLSearchParams(window.location.search)
  const code = params.get('error')
  if (!code) return null

  window.history.replaceState(window.history.state, '', window.location.pathname)
  return SIGN_IN_ERRORS[code] ?? 'Discord sign-in failed.'
}

/**
 * The member alert page: sign in with Discord, then switch each event alert on or off. An alert is a
 * Discord role, so switching it on gives the role and switching it off takes it away.
 *
 * Needs no Modbot account and sits outside the app shell, like the link page, whose sign-in cookie it
 * shares.
 */
export function AlertSignUp() {
  const [status, setStatus] = useState<AlertsPageStatus | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(takeSignInError)

  const load = useCallback(() => api.alertsPage().then(setStatus), [])

  useEffect(() => {
    load().catch((e: unknown) => setError(e instanceof ApiError ? e.message : 'Could not reach Modbot.'))
  }, [load])

  const run = (work: () => Promise<void>, fallback: string) => {
    setBusy(true)
    setError(null)
    work()
      .catch((e: unknown) => setError(e instanceof ApiError ? e.message : fallback))
      .finally(() => setBusy(false))
  }

  const setAlert = (roleId: string, on: boolean) =>
    run(async () => setStatus(await api.setAlert(roleId, on)), 'Could not change that alert.')

  const signOut = () =>
    run(async () => {
      await api.linkSignOut()
      await load()
    }, 'Could not sign out.')

  return (
    <div className="grid min-h-dvh place-items-center bg-background p-6">
      <div className="w-full min-w-0 max-w-[520px]">
        <Brand />
        <Card>
          <WizardHeader eyebrow={status?.serverName ?? 'Discord'} title="Event alerts" />
          <WizardBody>
            {!status ? (
              error ? (
                <ErrorText>{error}</ErrorText>
              ) : (
                <div className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
                  Loading…
                </div>
              )
            ) : !status.available ? (
              <ErrorText>Alert sign-up is not set up.</ErrorText>
            ) : !status.discord ? (
              <div className="space-y-4">
                <ErrorText>{error}</ErrorText>
                <Button asChild size="sm">
                  <a href={api.alertsSignInUrl}>Sign in with Discord</a>
                </Button>
              </div>
            ) : (
              <div className="space-y-4">
                <div className="flex items-center gap-2" style={{ fontSize: 'var(--text-small)' }}>
                  <span className="font-medium">{status.discord.username}</span>
                  <Button type="button" variant="ghost" size="sm" onClick={signOut} disabled={busy}>
                    Sign out
                  </Button>
                </div>
                <div className="space-y-1">
                  {status.alerts.map((alert) => (
                    <Switch
                      key={alert.roleId}
                      checked={alert.on}
                      disabled={busy}
                      onChange={(on) => setAlert(alert.roleId, on)}
                    >
                      {alert.name}
                    </Switch>
                  ))}
                </div>
                <ErrorText>{error}</ErrorText>
              </div>
            )}
          </WizardBody>
        </Card>
        <IssuesFoot />
      </div>
    </div>
  )
}
