import { useCallback, useEffect, useState } from 'react'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Textarea } from '@/components/ui/textarea'
import { api, ApiError, type TwitchCategory, type TwitchPostPlaces, type TwitchSettings } from '@/lib/api'
import { timeOfDay } from '@/lib/format'
import { placesEqual, TWITCH_WORDS } from '@/lib/twitch'
import { useStillAhead } from '@/lib/useStillAhead'
import { ConfirmButton, Fact, Field, NumberField, Outcome, PasswordField, Placeholder, Switch } from '../fields'
import { CopyValue } from '../discord/LinkingCard'
import { PostPlacesPicker } from '../PostPlacesPicker'
import { SettingsCard, SettingsSection } from '../SettingsCard'

/**
 * Settings → Twitch (Twitch design): the Twitch app's client id and secret, the channel, Check, the
 * poll's switch (Live), and the "We're live on Twitch" post: its words, how long a stream must be
 * live and how long between two, and the sites it goes to.
 *
 * No words explain the setup (CLAUDE.md): the how-to is the docs page `integrations/twitch`, which
 * says how to make the free Twitch app. The secret is never shown back; only that one is saved.
 * Nothing is ticked to start.
 */
export function TwitchSection() {
  const [data, setData] = useState<TwitchSettings | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(
    () =>
      api
        .twitchSettings()
        .then((next) => {
          setData(next)
          setError(null)
        })
        .catch((e: unknown) => setError(e instanceof ApiError ? e.message : 'Could not load Twitch settings.')),
    [],
  )

  useEffect(() => {
    void load()
  }, [load])

  return (
    <SettingsSection id="twitch" title="Twitch">
      {error || !data ? (
        <Placeholder tone={error ? 'danger' : 'loading'} onTryAgain={load}>
          {error}
        </Placeholder>
      ) : (
        <>
          <AppCard settings={data} onSaved={setData} />
          {(data.canGoLive || data.live) && <LiveCard settings={data} onSaved={setData} />}
          {(data.canSchedule || data.scheduleOn || data.scheduleRemoving) && <ScheduleCard settings={data} onSaved={setData} />}
          <PostCard settings={data} onSaved={setData} />
        </>
      )}
    </SettingsSection>
  )
}

/** What the page says after Twitch sends the browser back, by the server's `?twitch=` word. */
const SIGN_IN_RESULTS: Record<string, { ok: boolean; text: string }> = {
  'signed-in': { ok: true, text: 'Signed in.' },
  cancelled: { ok: false, text: 'Twitch sign-in was cancelled.' },
  expired: { ok: false, text: 'The Twitch sign-in took too long. Try again.' },
  'signed-out': { ok: false, text: 'You were signed out of Modbot before Twitch sent you back.' },
  used: { ok: false, text: 'This Twitch sign-in was already used.' },
  'wrong-channel': { ok: false, text: 'Twitch signed in another account than this channel.' },
  refused: { ok: false, text: 'Twitch did not finish the sign-in.' },
  unreachable: { ok: false, text: 'Could not reach Twitch.' },
  limited: { ok: false, text: 'Twitch is limiting Modbot.' },
}

/** The `?twitch=` word Twitch's sign-in came back with, read once and taken off the address. */
function useSignInResult() {
  const [result] = useState(() => {
    const word = new URLSearchParams(window.location.search).get('twitch')
    return word ? (SIGN_IN_RESULTS[word] ?? null) : null
  })

  useEffect(() => {
    if (!new URLSearchParams(window.location.search).has('twitch')) return
    window.history.replaceState(window.history.state, '', window.location.pathname + window.location.hash)
  }, [])

  return result
}

function AppCard({ settings, onSaved }: { settings: TwitchSettings; onSaved: (next: TwitchSettings) => void }) {
  // Null until somebody types, so a field follows what is stored: after a save, which may have
  // read the channel out of a pasted address, and after Forget.
  const [typedId, setTypedId] = useState<string | null>(null)
  const [typedChannel, setTypedChannel] = useState<string | null>(null)
  const [secret, setSecret] = useState('')
  const [busy, setBusy] = useState<'saving' | 'checking' | 'forgetting' | 'signing-in' | 'signing-out' | null>(null)
  const signInResult = useSignInResult()
  const [saved, setSaved] = useState<string | null>(signInResult?.ok ? signInResult.text : null)
  const [problem, setProblem] = useState<string | null>(signInResult && !signInResult.ok ? signInResult.text : null)
  const limitedUntil = useStillAhead(settings.limitedUntil)

  const clientId = typedId ?? settings.clientId ?? ''
  const channel = typedChannel ?? settings.channel ?? ''
  const changed =
    clientId.trim() !== (settings.clientId ?? '') ||
    channel.trim().toLowerCase() !== (settings.channel ?? '') ||
    secret.trim() !== ''

  const run = (kind: 'saving' | 'checking' | 'forgetting' | 'signing-out', call: () => Promise<TwitchSettings>, done?: string) => {
    setBusy(kind)
    setSaved(null)
    setProblem(null)

    call()
      .then((next) => {
        onSaved(next)
        if (kind !== 'checking') {
          setTypedId(null)
          setTypedChannel(null)
          setSecret('')
        }
        if (done) setSaved(done)
      })
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not save.'))
      .finally(() => setBusy(null))
  }

  const save = () =>
    run(
      'saving',
      () =>
        api.setTwitchSettings({
          clientId: clientId.trim(),
          channel: channel.trim(),
          ...(secret.trim() ? { clientSecret: secret.trim() } : {}),
        }),
      'Saved.',
    )

  const check = () => run('checking', () => api.checkTwitch())
  const forget = () => run('forgetting', () => api.forgetTwitchSettings())
  const signOut = () => run('signing-out', () => api.twitchSignOut())

  // Leaves the page for Twitch's; only a refusal before that comes back here.
  const signIn = () => {
    setBusy('signing-in')
    setSaved(null)
    setProblem(null)

    api
      .startTwitchSignIn()
      .then(({ url }) => window.location.assign(url))
      .catch((e: unknown) => {
        setProblem(e instanceof ApiError ? e.message : 'Could not reach Twitch.')
        setBusy(null)
      })
  }

  const result = settings.check
  const checked = result !== null && !result.problem

  return (
    <SettingsCard
      title="App"
      footer={
        <>
          <Button type="button" size="xs" disabled={busy !== null || !changed} onClick={save}>
            {busy === 'saving' ? 'Saving…' : 'Save'}
          </Button>
          <Button
            type="button"
            size="xs"
            variant="outline"
            disabled={
              busy !== null || changed || !settings.clientId || !settings.secretStored || !settings.channel || limitedUntil !== null
            }
            onClick={check}
          >
            {busy === 'checking' ? 'Checking…' : 'Check'}
          </Button>
          <Button
            type="button"
            size="xs"
            variant="outline"
            disabled={busy !== null || changed || !checked || !settings.callbackAddress || limitedUntil !== null}
            onClick={signIn}
          >
            {!settings.callbackAddress ? 'Needs a public address' : busy === 'signing-in' ? 'Signing in…' : 'Sign in to Twitch'}
          </Button>
          {settings.signedInAs && (
            <ConfirmButton variant="outline" disabled={busy !== null} onConfirm={signOut}>
              Sign out
            </ConfirmButton>
          )}
          {(settings.clientId || settings.secretStored || settings.channel) && (
            <ConfirmButton variant="outline" disabled={busy !== null} onConfirm={forget}>
              Forget
            </ConfirmButton>
          )}
          <Outcome tone="ok">{saved}</Outcome>
          <Outcome tone="problem">{problem}</Outcome>
        </>
      }
    >
      <Fact label="Client secret" value={settings.secretStored ? 'Saved' : 'Not set'} />
      <Field label="Client id" mono value={clientId} maxLength={100} onChange={setTypedId} />
      <PasswordField label="Client secret" mono value={secret} onChange={setSecret} />
      <Field label="Channel" value={channel} maxLength={200} onChange={setTypedChannel} />

      <CopyValue label="Redirect address" value={settings.callbackAddress} />

      {result && !result.problem && <Fact label="Channel" value={result.channelName ?? settings.channel ?? '—'} />}
      {settings.signedInAs && <Fact label="Signed in as" value={settings.signedInAs} />}
      <Outcome tone="problem">{settings.signInProblem}</Outcome>

      {limitedUntil ? (
        <Outcome tone="problem">Twitch is limiting Modbot. Try again after {timeOfDay(limitedUntil)}.</Outcome>
      ) : (
        <Outcome tone="problem">{result?.problem}</Outcome>
      )}
    </SettingsCard>
  )
}

/** The poll: the one switch that stops every call to Twitch for live status. */
function LiveCard({ settings, onSaved }: { settings: TwitchSettings; onSaved: (next: TwitchSettings) => void }) {
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)

  const setLive = (live: boolean) => {
    setBusy(true)
    setProblem(null)

    api
      .setTwitchSettings({ live })
      .then(onSaved)
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not save.'))
      .finally(() => setBusy(false))
  }

  return (
    <SettingsCard title="Live" footer={<Outcome tone="problem">{problem}</Outcome>}>
      <Switch checked={settings.live} disabled={busy || (!settings.live && !settings.canGoLive)} onChange={setLive}>
        Live
      </Switch>
      {settings.live && settings.polledAt && <Fact label="Last answer" value={timeOfDay(settings.polledAt)} />}
      <Outcome tone="problem">{settings.live ? settings.pollProblem : null}</Outcome>
    </SettingsCard>
  )
}

/**
 * The Twitch schedule: Keep Twitch schedule updated, the category every entry gets (found by name),
 * and Delete Modbot's entries from Twitch. The sending is the calendar's; this is only its switches.
 */
function ScheduleCard({ settings, onSaved }: { settings: TwitchSettings; onSaved: (next: TwitchSettings) => void }) {
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const [query, setQuery] = useState('')
  const [found, setFound] = useState<TwitchCategory[] | null>(null)

  const run = (call: () => Promise<TwitchSettings>, then?: () => void) => {
    setBusy(true)
    setProblem(null)

    call()
      .then((next) => {
        onSaved(next)
        then?.()
      })
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not save.'))
      .finally(() => setBusy(false))
  }

  const search = () => {
    setBusy(true)
    setProblem(null)

    api
      .searchTwitchCategories(query.trim())
      .then(setFound)
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not search.'))
      .finally(() => setBusy(false))
  }

  const choose = (category: TwitchCategory | null) =>
    run(
      () => api.setTwitchSettings({ scheduleCategoryId: category?.id ?? '', scheduleCategoryName: category?.name ?? '' }),
      () => {
        setFound(null)
        setQuery('')
      },
    )

  return (
    <SettingsCard title="Schedule" footer={<Outcome tone="problem">{problem}</Outcome>}>
      <Switch
        checked={settings.scheduleOn}
        disabled={busy || settings.scheduleRemoving || (!settings.scheduleOn && !settings.canSchedule)}
        onChange={(scheduleOn) => run(() => api.setTwitchSettings({ scheduleOn }))}
      >
        Keep Twitch schedule updated
      </Switch>

      <Fact label="Category" value={settings.scheduleCategoryName ?? 'None'} />
      <div className="flex items-end gap-2">
        <div className="min-w-0 flex-1">
          <Field label="Search categories" value={query} maxLength={100} onChange={setQuery} />
        </div>
        <Button type="button" size="xs" variant="outline" disabled={busy || query.trim() === ''} onClick={search}>
          Search
        </Button>
      </div>
      {found && (
        <div role="group" aria-label="Categories found" className="flex flex-wrap gap-2">
          {found.length === 0 && <span className="text-muted-foreground">No categories</span>}
          {found.map((c) => (
            <Button key={c.id} type="button" size="xs" variant="outline" disabled={busy} onClick={() => choose(c)}>
              {c.name}
            </Button>
          ))}
        </div>
      )}
      {settings.scheduleCategoryId && (
        <Button type="button" size="xs" variant="outline" disabled={busy} onClick={() => choose(null)}>
          No category
        </Button>
      )}

      {settings.scheduleRemoving && <Fact label="Entries" value="Deleting…" />}
      <ConfirmButton
        variant="outline"
        disabled={busy || settings.scheduleRemoving || !settings.canSchedule}
        onConfirm={() => run(() => api.removeTwitchEntries())}
      >
        Delete Modbot's entries from Twitch
      </ConfirmButton>
    </SettingsCard>
  )
}

/**
 * The "We're live on Twitch" post: its title and text, with the stream's title, category and the
 * channel's link put in where the words {title}, {category} and {link} stand; how many minutes the
 * stream is live before it posts; how many hours between two; and the sites it goes to, all unticked
 * to start. The sending is the Marketing tab's, so the post shows there like any other.
 */
function PostCard({ settings, onSaved }: { settings: TwitchSettings; onSaved: (next: TwitchSettings) => void }) {
  const [title, setTitle] = useState(settings.postTitle)
  const [text, setText] = useState(settings.postText)
  const [minutes, setMinutes] = useState(String(settings.postAfterMinutes))
  const [hours, setHours] = useState(String(settings.postEveryHours))
  const [places, setPlaces] = useState<TwitchPostPlaces>(settings.places)
  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState<string | null>(null)
  const [problem, setProblem] = useState<string | null>(null)

  const changed =
    title !== settings.postTitle ||
    text !== settings.postText ||
    minutes.trim() !== String(settings.postAfterMinutes) ||
    hours.trim() !== String(settings.postEveryHours) ||
    !placesEqual(places, settings.places)

  const save = () => {
    setBusy(true)
    setSaved(null)
    setProblem(null)

    api
      .setTwitchSettings({
        postTitle: title,
        postText: text,
        postAfterMinutes: Number(minutes),
        postEveryHours: Number(hours),
        places,
      })
      .then((next) => {
        onSaved(next)
        setSaved('Saved.')
      })
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not save.'))
      .finally(() => setBusy(false))
  }

  return (
    <SettingsCard
      title="Live post"
      span={12}
      footer={
        <>
          <Button type="button" size="xs" disabled={busy || !changed} onClick={save}>
            {busy ? 'Saving…' : 'Save'}
          </Button>
          <Outcome tone="ok">{saved}</Outcome>
          <Outcome tone="problem">{problem}</Outcome>
        </>
      }
    >
      <div className="flex flex-col gap-3">
        <label className="flex flex-col gap-1" style={{ fontSize: 'var(--text-small)' }}>
          <span className="text-muted-foreground">Title</span>
          <Input value={title} maxLength={200} onChange={(e) => setTitle(e.target.value)} />
        </label>
        <WordButtons onInsert={(word) => setTitle((current) => current + word)} />

        <label className="flex flex-col gap-1" style={{ fontSize: 'var(--text-small)' }}>
          <span className="text-muted-foreground">Text</span>
          <Textarea rows={4} value={text} maxLength={2000} onChange={(e) => setText(e.target.value)} />
        </label>
        <WordButtons onInsert={(word) => setText((current) => current + word)} />

        <div className="grid gap-3 sm:grid-cols-2">
          <NumberField label="Minutes live" value={minutes} min={1} max={60} onChange={setMinutes} />
          <NumberField label="Hours between posts" value={hours} min={1} max={168} onChange={setHours} />
        </div>

        <PostPlacesPicker places={places} setPlaces={setPlaces} vrChatRoles={settings.vrChatRoles} />
      </div>
    </SettingsCard>
  )
}

/** Buttons that put the stream's title, category or the channel's link into the words above. */
function WordButtons({ onInsert }: { onInsert: (word: string) => void }) {
  return (
    <div className="flex flex-wrap gap-2">
      {TWITCH_WORDS.map((w) => (
        <Button key={w.word} type="button" size="xs" variant="outline" onClick={() => onInsert(w.word)}>
          {w.label}
        </Button>
      ))}
    </div>
  )
}
