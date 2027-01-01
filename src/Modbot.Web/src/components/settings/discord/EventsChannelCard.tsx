import { useCallback, useEffect, useState } from 'react'
import { ChannelPicker } from '@/components/discord/ChannelPicker'
import { EmptyRow } from '@/components/PanelGrid'
import { Button } from '@/components/ui/button'
import { api, ApiError, type DiscordChannelPermission, type DiscordEventsChannelSettings } from '@/lib/api'
import { Outcome } from '../fields'
import { SettingsCard } from '../SettingsCard'

/** The channel post is an embed with a link. */
const BOT_NEEDS: DiscordChannelPermission[] = ['viewChannel', 'sendMessages', 'embedLinks']

/**
 * Settings → Discord → Events channel: the channel a new calendar event starts with for its channel
 * post. Its own card with its own Save, because it saves to its own endpoint.
 */
export function EventsChannelCard() {
  const [data, setData] = useState<DiscordEventsChannelSettings | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(
    () =>
      api
        .discordEventsChannelSettings()
        .then((next) => {
          setData(next)
          setError(null)
        })
        .catch((e: unknown) =>
          setError(e instanceof ApiError ? e.message : 'Could not load events channel.'),
        ),
    [],
  )

  useEffect(() => {
    void load()
  }, [load])

  if (error || !data) {
    return (
      <SettingsCard title="Events channel">
        <EmptyRow className="px-0" tone={error ? 'danger' : 'loading'} onTryAgain={load}>{error}</EmptyRow>
      </SettingsCard>
    )
  }

  return <EventsChannelForm settings={data} onSaved={setData} />
}

function EventsChannelForm({
  settings,
  onSaved,
}: {
  settings: DiscordEventsChannelSettings
  onSaved: (next: DiscordEventsChannelSettings) => void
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
      .setDiscordEventsChannelSettings({ channelId: channelId || null })
      .then((next) => {
        onSaved(next)
        setSaved(true)
      })
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not save.'))
      .finally(() => setBusy(false))
  }

  return (
    <SettingsCard
      title="Events channel"
      footer={
        <>
          <Button type="button" size="xs" onClick={save} disabled={busy}>
            {busy ? 'Saving…' : 'Save events channel'}
          </Button>
          <Outcome tone="ok">{saved && 'Saved.'}</Outcome>
          <Outcome tone="problem">{problem}</Outcome>
        </>
      }
    >
      <div className="flex max-w-lg flex-col gap-3">
        <ChannelPicker label="Events channel" value={channelId} onChange={setChannelId} needs={BOT_NEEDS} allowNone />
      </div>
    </SettingsCard>
  )
}
