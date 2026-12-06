import { useCallback, useEffect, useState } from 'react'
import { ChannelPicker } from '@/components/discord/ChannelPicker'
import { EmptyRow } from '@/components/PanelGrid'
import { Button } from '@/components/ui/button'
import { api, ApiError, type DiscordChannelPermission, type DiscordMessageLogSettings } from '@/lib/api'
import { Outcome } from '../fields'
import { SettingsCard } from '../SettingsCard'

/** The staff channel gets one embed for each edit or delete. */
const BOT_NEEDS: DiscordChannelPermission[] = ['viewChannel', 'sendMessages', 'embedLinks']

/**
 * Settings → Discord → Message log: the staff channel Discord message edits and deletes are posted
 * in. Its own card with its own Save, because it saves to its own endpoint.
 */
export function MessageLogCard() {
  const [data, setData] = useState<DiscordMessageLogSettings | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(
    () =>
      api
        .discordMessageLogSettings()
        .then((next) => {
          setData(next)
          setError(null)
        })
        .catch((e: unknown) =>
          setError(e instanceof ApiError ? e.message : 'Could not load message log settings.'),
        ),
    [],
  )

  useEffect(() => {
    void load()
  }, [load])

  if (error || !data) {
    return (
      <SettingsCard title="Message log">
        <EmptyRow className="px-0" tone={error ? 'danger' : 'loading'} onTryAgain={load}>{error}</EmptyRow>
      </SettingsCard>
    )
  }

  return <MessageLogForm settings={data} onSaved={setData} />
}

function MessageLogForm({
  settings,
  onSaved,
}: {
  settings: DiscordMessageLogSettings
  onSaved: (next: DiscordMessageLogSettings) => void
}) {
  const [channelId, setChannelId] = useState(settings.channelId ?? '')

  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)

  const save = () => {
    setBusy(true)
    setSaved(false)
    setProblem(null)

    api
      .setDiscordMessageLogSettings({ channelId })
      .then((next) => {
        onSaved(next)
        setSaved(true)
      })
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not save.'))
      .finally(() => setBusy(false))
  }

  return (
    <SettingsCard
      title="Message log"
      footer={
        <>
          <Button type="button" size="xs" onClick={save} disabled={busy}>
            {busy ? 'Saving…' : 'Save message log'}
          </Button>
          <Outcome tone="ok">{saved && 'Saved.'}</Outcome>
          <Outcome tone="problem">{problem}</Outcome>
        </>
      }
    >
      <div className="flex max-w-lg flex-col gap-3">
        <ChannelPicker label="Log channel" value={channelId} onChange={setChannelId} needs={BOT_NEEDS} />
      </div>
    </SettingsCard>
  )
}
