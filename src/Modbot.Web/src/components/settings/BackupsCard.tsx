import { useCallback, useEffect, useState } from 'react'
import { Button } from '@/components/ui/button'
import { Select } from '@/components/ui/select'
import { Table, Td, Th, Tr } from '@/components/ui/data-table'
import { dateTime } from '@/components/charts/format'
import { timeOfDay } from '@/lib/format'
import { api, ApiError, type BackupSettings, type BackupWhere, type RecoveryKeyCheck } from '@/lib/api'
import { Checkbox, ConfirmButton, Field, NumberField, Outcome, PasswordField, Row, Switch } from './fields'
import { SettingsCard } from './SettingsCard'
import { bytes } from './units'

/**
 * Backups (scheduled backups plan, 2026-12-05, Decided 14): the schedule, where backups go, the
 * recovery key, Back up now, and the newest runs.
 *
 * The recovery key's private half arrives once, from the answer that made it, and is held only in
 * this card's state: ticking "I saved the recovery key" drops it, and so does leaving the page. The
 * server never has it to send again. Backups cannot be turned on until the tick is there.
 *
 * Controls only, per CLAUDE.md: the reasoning is in the plan and in the docs page.
 */
/**
 * `admin`: the recovery key, the bucket, On, Where and Folder are Administrators only on the server
 * (a backup holds every secret and the key to them); for anyone else those controls are hidden or
 * greyed out.
 */
export function BackupsCard({ admin }: { admin: boolean }) {
  const [view, setView] = useState<BackupSettings | null>(null)
  const [problem, setProblem] = useState<string | null>(null)

  const load = useCallback(
    () =>
      api
        .backupSettings()
        .then((next) => {
          setView(next)
          setProblem(null)
        })
        .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not load backups.')),
    [],
  )

  useEffect(() => void load(), [load])

  // While a backup is being made, look again now and then so the run appears when it ends.
  useEffect(() => {
    if (!view?.running) return
    const timer = setInterval(() => void load(), 10_000)
    return () => clearInterval(timer)
  }, [view?.running, load])

  if (!view)
    return (
      <SettingsCard title="Backups" span={12}>
        <Outcome tone="problem">{problem}</Outcome>
      </SettingsCard>
    )

  return <BackupsForm view={view} admin={admin} onChange={setView} reload={load} />
}

function BackupsForm({
  view,
  admin,
  onChange,
  reload,
}: {
  view: BackupSettings
  admin: boolean
  onChange: (next: BackupSettings) => void
  reload: () => Promise<void>
}) {
  const [on, setOn] = useState(view.on)
  const [where, setWhere] = useState<BackupWhere>(view.where)
  const [folder, setFolder] = useState(view.folder ?? '')
  const [every, setEvery] = useState(view.every)
  const [atHour, setAtHour] = useState(String(view.atHour))
  const [keep, setKeep] = useState(String(view.keep))
  const [saving, setSaving] = useState(false)
  const [saved, setSaved] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const [started, setStarted] = useState(false)

  const dirty =
    on !== view.on ||
    where !== view.where ||
    folder !== (view.folder ?? '') ||
    every !== view.every ||
    Number(atHour) !== view.atHour ||
    Number(keep) !== view.keep

  const fail = (e: unknown, fallback: string) => setProblem(e instanceof ApiError ? e.message : fallback)

  const save = () => {
    setSaving(true)
    setSaved(false)
    setProblem(null)
    api
      .setBackupSettings({
        on,
        where,
        folder: folder.trim() || null,
        every,
        atHour: Number(atHour),
        keep: Number(keep) || 0,
      })
      .then((next) => {
        onChange(next)
        setSaved(true)
      })
      .catch((e: unknown) => fail(e, 'Could not save.'))
      .finally(() => setSaving(false))
  }

  const backUpNow = () => {
    setProblem(null)
    setStarted(false)
    api
      .backUpNow()
      .then(() => {
        setStarted(true)
        // The run row appears once the service has picked the request up.
        window.setTimeout(() => void reload(), 2_000)
      })
      .catch((e: unknown) => fail(e, 'Could not start a backup.'))
  }

  return (
    <SettingsCard
      title="Backups"
      span={12}
      footer={
        <>
          <Button size="xs" disabled={!dirty || saving} onClick={save}>
            {saving ? 'Saving…' : 'Save'}
          </Button>
          <Button
            size="xs"
            variant="outline"
            disabled={view.running || !view.hasRecoveryKey || view.toolsProblem !== null}
            onClick={backUpNow}
          >
            {view.running ? 'Backing up…' : 'Back up now'}
          </Button>
          <Outcome tone="ok">{(saved && !dirty && 'Saved.') || (started && !view.running && 'Started.')}</Outcome>
          <Outcome tone="problem">{problem}</Outcome>
        </>
      }
    >
      {view.toolsProblem && <Outcome tone="problem">{view.toolsProblem}</Outcome>}

      <RecoveryKeyPart view={view} admin={admin} onChange={onChange} />

      <Switch checked={on} disabled={!admin || (!view.recoveryKeySaved && !view.on)} onChange={setOn}>
        On
      </Switch>

      <div className="grid max-w-3xl items-end gap-3 sm:grid-cols-2 lg:grid-cols-3">
        <label className="flex flex-col gap-1" style={{ fontSize: 'var(--text-small)' }}>
          <span className="text-muted-foreground">Where</span>
          <Select aria-label="Where" value={where} disabled={!admin} onChange={(next) => setWhere(next as BackupWhere)}>
            <option value="automatic">Automatic</option>
            <option value="folder">Folder</option>
            <option value="bucket" disabled={!view.bucketReady}>
              Bucket
            </option>
            <option value="both" disabled={!view.bucketReady}>
              Folder and bucket
            </option>
          </Select>
        </label>
        <Field
          label="Folder"
          placeholder={view.defaultFolder}
          value={folder}
          mono
          disabled={!admin}
          onChange={setFolder}
        />
        <label className="flex flex-col gap-1" style={{ fontSize: 'var(--text-small)' }}>
          <span className="text-muted-foreground">Every</span>
          <Select aria-label="Every" value={every} onChange={(next) => setEvery(next as 'day' | 'week')}>
            <option value="day">Day</option>
            <option value="week">Week</option>
          </Select>
        </label>
        <label className="flex flex-col gap-1" style={{ fontSize: 'var(--text-small)' }}>
          <span className="text-muted-foreground">At</span>
          <Select aria-label="At" value={atHour} onChange={setAtHour}>
            {Array.from({ length: 24 }, (_, hour) => (
              <option key={hour} value={String(hour)}>
                {hourLabel(hour)}
              </option>
            ))}
          </Select>
        </label>
        <NumberField label="Keep newest" value={keep} min={2} max={90} onChange={setKeep} />
      </div>

      <div className="max-w-lg">
        <Row label="Goes to" value={WRITES_TO[view.writesTo]} />
        <Row label="Stored" value={bytes(view.storedBytes)} mono />
      </div>

      {admin && <BucketPart view={view} onChange={onChange} />}

      <Runs view={view} />
    </SettingsCard>
  )
}

const WRITES_TO: Record<BackupSettings['writesTo'], string> = {
  folder: 'Folder',
  bucket: 'Bucket',
  both: 'Folder and bucket',
}

/** "03:00 UTC (04:00 here)": the hour the server keeps, beside what it is where the reader is. */
function hourLabel(hour: number): string {
  const utc = `${String(hour).padStart(2, '0')}:00 UTC`
  const at = new Date(Date.UTC(2026, 0, 15, hour))
  return at.getTimezoneOffset() === 0 ? utc : `${utc} (${timeOfDay(at.toISOString())} here)`
}

/** The recovery key: made, shown once, ticked as saved, and checked. */
function RecoveryKeyPart({
  view,
  admin,
  onChange,
}: {
  view: BackupSettings
  admin: boolean
  onChange: (next: BackupSettings) => void
}) {
  // The private half, held only until it is ticked as saved or the page is left.
  const [shown, setShown] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [copied, setCopied] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const [pasted, setPasted] = useState('')
  const [check, setCheck] = useState<RecoveryKeyCheck['result'] | null>(null)

  const fail = (e: unknown, fallback: string) => setProblem(e instanceof ApiError ? e.message : fallback)

  const make = () => {
    setBusy(true)
    setProblem(null)
    setCopied(false)
    api
      .makeRecoveryKey()
      .then((key) => {
        setShown(key.privateKey)
        return api.backupSettings().then(onChange)
      })
      .catch((e: unknown) => fail(e, 'Could not make a recovery key.'))
      .finally(() => setBusy(false))
  }

  const tick = (saved: boolean) => {
    setProblem(null)
    api
      .setRecoveryKeySaved(saved)
      .then((next) => {
        onChange(next)
        if (saved) setShown(null)
      })
      .catch((e: unknown) => fail(e, 'Could not save.'))
  }

  const copy = () => {
    if (!shown) return
    void navigator.clipboard.writeText(shown).then(() => setCopied(true))
  }

  const download = () => {
    if (!shown) return
    const file = new Blob([`# Modbot backup recovery key\n${shown}\n`], { type: 'text/plain' })
    const link = document.createElement('a')
    link.href = URL.createObjectURL(file)
    link.download = 'modbot-recovery-key.txt'
    link.click()
    URL.revokeObjectURL(link.href)
  }

  const checkKey = () => {
    setProblem(null)
    setCheck(null)
    api
      .checkRecoveryKey(pasted)
      .then((answer) => {
        setCheck(answer.result)
        setPasted('')
      })
      .catch((e: unknown) => fail(e, 'Could not check the key.'))
  }

  return (
    <div className="flex flex-col gap-3">
      {shown && (
        <div className="flex flex-col gap-2">
          <code className="block max-w-3xl break-all rounded-sm border border-(length:--hairline) bg-muted p-2 font-mono">
            {shown}
          </code>
          <div className="flex flex-wrap items-center gap-2">
            <Button size="xs" variant="outline" onClick={copy}>
              Copy
            </Button>
            <Button size="xs" variant="outline" onClick={download}>
              Download
            </Button>
            <Outcome tone="ok">{copied && 'Copied.'}</Outcome>
          </div>
        </div>
      )}

      {admin && (
        <div className="flex flex-wrap items-center gap-3">
          {view.hasRecoveryKey ? (
            <>
              <Checkbox checked={view.recoveryKeySaved} onChange={tick}>
                I saved the recovery key
              </Checkbox>
              <ConfirmButton variant="outline" confirm="Make a new key" disabled={busy} onConfirm={make}>
                New recovery key
              </ConfirmButton>
            </>
          ) : (
            <Button size="xs" disabled={busy || view.toolsProblem !== null} onClick={make}>
              Make a recovery key
            </Button>
          )}
          <Outcome tone="problem">{problem}</Outcome>
        </div>
      )}

      {view.hasRecoveryKey && (
        <div className="flex max-w-3xl flex-wrap items-end gap-2">
          <div className="min-w-64 flex-1">
            <PasswordField label="Check my recovery key" value={pasted} mono onChange={setPasted} />
          </div>
          <Button size="xs" variant="outline" disabled={pasted.trim() === ''} onClick={checkKey}>
            Check
          </Button>
          {check && <Outcome tone={check === 'opens' || check === 'matches' ? 'ok' : 'problem'}>{CHECK[check]}</Outcome>}
        </div>
      )}
    </div>
  )
}

/**
 * A bucket for backups only (plan step 8b). Without one, backups use the evidence bucket when
 * evidence is in one. Saved only after a test write, read and delete passes; the secret is never
 * sent back, only whether one is stored.
 */
function BucketPart({ view, onChange }: { view: BackupSettings; onChange: (next: BackupSettings) => void }) {
  const own = view.bucket
  const [bucket, setBucket] = useState(own?.bucket ?? '')
  const [endpoint, setEndpoint] = useState(own?.endpoint ?? '')
  const [accessKeyId, setAccessKeyId] = useState(own?.accessKeyId ?? '')
  const [secret, setSecret] = useState('')
  const [region, setRegion] = useState(own?.region ?? '')
  const [prefix, setPrefix] = useState(own?.prefix ?? '')
  const [pathStyle, setPathStyle] = useState(own?.usePathStyle ?? false)
  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)

  const save = () => {
    setBusy(true)
    setSaved(false)
    setProblem(null)
    api
      .setBackupBucket({ bucket, endpoint, accessKeyId, secretAccessKey: secret, region, prefix, usePathStyle: pathStyle })
      .then((result) => {
        if (result.ok && result.settings) {
          onChange(result.settings)
          setSecret('')
          setSaved(true)
        } else {
          setProblem(result.error ?? 'Could not save.')
        }
      })
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not save.'))
      .finally(() => setBusy(false))
  }

  const forget = () => {
    setProblem(null)
    api
      .clearBackupBucket()
      .then((next) => {
        onChange(next)
        setBucket('')
        setEndpoint('')
        setAccessKeyId('')
        setRegion('')
        setPrefix('')
        setPathStyle(false)
      })
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not save.'))
  }

  return (
    <details className="max-w-3xl" open={own !== null}>
      <summary className="cursor-pointer text-muted-foreground" style={{ fontSize: 'var(--text-small)' }}>
        Bucket for backups
      </summary>
      <div className="mt-2 flex flex-col gap-3">
        <div className="grid items-end gap-3 sm:grid-cols-2">
          <Field label="Bucket" value={bucket} mono onChange={setBucket} />
          <Field label="Endpoint" placeholder="https://" value={endpoint} mono onChange={setEndpoint} />
          <Field label="Access key ID" value={accessKeyId} mono onChange={setAccessKeyId} />
          <PasswordField
            label="Secret access key"
            placeholder={own?.secretStored ? '(stored)' : undefined}
            value={secret}
            mono
            onChange={setSecret}
          />
          <Field label="Region" placeholder="us-east-1" value={region} mono onChange={setRegion} />
          <Field label="Prefix" value={prefix} mono onChange={setPrefix} />
        </div>
        <Checkbox checked={pathStyle} onChange={setPathStyle}>
          Path-style addresses
        </Checkbox>
        <div className="flex flex-wrap items-center gap-2">
          <Button size="xs" variant="outline" disabled={busy || bucket.trim() === ''} onClick={save}>
            {busy ? 'Testing…' : 'Test and save'}
          </Button>
          {own && (
            <ConfirmButton variant="ghost" confirm="Forget the bucket" onConfirm={forget}>
              Forget
            </ConfirmButton>
          )}
          <Outcome tone="ok">{saved && 'Saved.'}</Outcome>
          <Outcome tone="problem">{problem}</Outcome>
        </div>
      </div>
    </details>
  )
}

const CHECK: Record<RecoveryKeyCheck['result'], string> = {
  opens: 'Opens the newest backup.',
  matches: 'Right key. No backup yet.',
  wrongKey: 'Wrong key.',
  notAKey: 'Not a recovery key.',
}

/** The newest runs, newest first. */
function Runs({ view }: { view: BackupSettings }) {
  if (view.runs.length === 0) return null

  return (
    <div className="-mx-(--panel-pad)">
      <Table
        head={
          <Tr>
            <Th>Started</Th>
            <Th>Result</Th>
            <Th>Size</Th>
            <Th>Checks</Th>
            <Th>Test restore</Th>
          </Tr>
        }
      >
        {view.runs.map((run) => (
          <Tr key={run.id}>
            <Td className="font-mono whitespace-nowrap">{dateTime(run.startedAt)}</Td>
            <Td className={run.outcome === 'failed' ? 'text-destructive' : undefined}>
              {run.outcome === 'ok' ? 'Done' : run.outcome === 'running' ? 'Running' : `Failed: ${run.error ?? ''}`}
              {run.manual && ' (by hand)'}
            </Td>
            <Td className="font-mono whitespace-nowrap">{run.bytes === null ? '' : bytes(run.bytes)}</Td>
            <Td>{run.checkResult ?? ''}</Td>
            <Td className={run.restoreTestPassed === false ? 'text-destructive' : undefined}>
              {run.restoreTestResult ?? ''}
            </Td>
          </Tr>
        ))}
      </Table>
    </div>
  )
}
