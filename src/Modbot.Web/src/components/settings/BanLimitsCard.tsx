import { useCallback, useEffect, useState } from 'react'
import { ChannelPicker } from '@/components/discord/ChannelPicker'
import { EmptyRow } from '@/components/PanelGrid'
import { Button } from '@/components/ui/button'
import { api, ApiError, type BanLimitLocked, type BanLimitSettings, type DiscordChannelPermission } from '@/lib/api'
import { NumberField, Outcome, Switch } from './fields'
import { SettingsCard } from './SettingsCard'

/** The staff channel gets one embed each time somebody reaches a limit. */
const ALERT_NEEDS: DiscordChannelPermission[] = ['viewChannel', 'sendMessages', 'embedLinks']

const MAX_LIMIT = 1000

/**
 * Settings → Moderation → Ban limits: how many bans one person may make in an hour and in a day,
 * where staff are told when somebody reaches it, whether the bot also takes away that person's
 * VRChat roles that can ban, and lifting the lock from somebody who has reached it. Its own card
 * with its own Save, because it saves to its own endpoint.
 */
export function BanLimitsCard() {
  const [data, setData] = useState<BanLimitSettings | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(
    () =>
      api
        .banLimitSettings()
        .then((next) => {
          setData(next)
          setError(null)
        })
        .catch((e: unknown) => setError(e instanceof ApiError ? e.message : 'Could not load the ban limits.')),
    [],
  )

  useEffect(() => {
    void load()
  }, [load])

  if (error || !data) {
    return (
      <SettingsCard title="Ban limits" span={12}>
        <EmptyRow className="px-0" tone={error ? 'danger' : 'loading'} onTryAgain={load}>{error}</EmptyRow>
      </SettingsCard>
    )
  }

  return <BanLimitsForm settings={data} onSaved={setData} reload={load} />
}

function BanLimitsForm({
  settings,
  onSaved,
  reload,
}: {
  settings: BanLimitSettings
  onSaved: (next: BanLimitSettings) => void
  reload: () => Promise<void>
}) {
  const [on, setOn] = useState(settings.on)
  const [perHour, setPerHour] = useState(String(settings.perHour))
  const [perDay, setPerDay] = useState(String(settings.perDay))
  const [channelId, setChannelId] = useState(settings.channelId ?? '')
  const [removesRoles, setRemovesRoles] = useState(settings.removesRoles)

  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)

  const save = () => {
    setBusy(true)
    setSaved(false)
    setProblem(null)

    api
      .setBanLimitSettings({
        on,
        perHour: Number(perHour),
        perDay: Number(perDay),
        channelId: channelId || null,
        removesRoles,
      })
      .then((next) => {
        onSaved(next)
        setSaved(true)
      })
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not save.'))
      .finally(() => setBusy(false))
  }

  return (
    <SettingsCard
      title="Ban limits"
      span={12}
      footer={
        <>
          <Button type="button" size="xs" onClick={save} disabled={busy}>
            {busy ? 'Saving…' : 'Save ban limits'}
          </Button>
          <Outcome tone="ok">{saved && 'Saved.'}</Outcome>
          <Outcome tone="problem">{problem}</Outcome>
        </>
      }
    >
      <div className="flex max-w-lg flex-col gap-3">
        <Switch checked={on} onChange={setOn}>
          Limit bans per person
        </Switch>
        <div className="grid grid-cols-2 gap-3">
          <NumberField label="Bans an hour" value={perHour} min={1} max={MAX_LIMIT} onChange={setPerHour} />
          <NumberField label="Bans a day" value={perDay} min={1} max={MAX_LIMIT} onChange={setPerDay} />
        </div>
        <ChannelPicker label="Staff channel" value={channelId} onChange={setChannelId} needs={ALERT_NEEDS} />
        <Switch checked={removesRoles} onChange={setRemovesRoles}>
          Remove VRChat roles that can ban
        </Switch>
      </div>

      {settings.locked.length > 0 && (
        <div className="flex max-w-lg flex-col gap-1">
          <span className="text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
            Locked
          </span>
          {settings.locked.map((person) => (
            <LockedRow key={person.personKey} person={person} onUnlocked={reload} />
          ))}
        </div>
      )}
    </SettingsCard>
  )
}

function LockedRow({ person, onUnlocked }: { person: BanLimitLocked; onUnlocked: () => Promise<void> }) {
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)

  const unlock = () => {
    setBusy(true)
    setProblem(null)

    api
      .unlockBanLimit(person.personKey)
      .then(onUnlocked)
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not unlock.'))
      .finally(() => setBusy(false))
  }

  return (
    <div className="flex flex-col gap-1">
      <div className="flex flex-wrap items-center justify-between gap-2" style={{ fontSize: 'var(--text-small)' }}>
        <span className="min-w-0 break-words">
          {person.displayName} ({person.count} {person.window === 'hour' ? 'an hour' : 'a day'})
        </span>
        <Button type="button" size="xs" variant="outline" onClick={unlock} disabled={busy}>
          {busy ? 'Unlocking…' : 'Unlock'}
        </Button>
      </div>
      <Outcome tone="problem">{problem}</Outcome>
    </div>
  )
}
