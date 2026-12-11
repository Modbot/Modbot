import { useCallback, useEffect, useState } from 'react'
import { ArrowDown, ArrowUp, Plus, Trash2 } from 'lucide-react'
import { RolePicker } from '@/components/discord/RolePicker'
import { EmptyRow } from '@/components/PanelGrid'
import { Button } from '@/components/ui/button'
import { api, ApiError, type AlertSignUpSettings } from '@/lib/api'
import { useDiscordRoles } from '@/lib/discordLists'
import { Field, Outcome } from '../fields'
import { SettingsCard } from '../SettingsCard'

/** One alert row being edited. `key` is only for React. */
type Row = { key: number; roleId: string; name: string }

let lastKey = 0

function newRow(roleId = '', name = ''): Row {
  lastKey += 1
  return { key: lastKey, roleId, name }
}

function rowsOf(settings: AlertSignUpSettings): Row[] {
  return settings.alerts.map((a) => newRow(a.roleId, a.name))
}

/** What goes to the server. */
const inputOf = (rows: Row[]) => rows.map((r) => ({ name: r.name, roleId: r.roleId }))

/**
 * Settings → Discord → Alert sign-up: the event alerts the member page offers. Each alert is one
 * Discord role; switching it on gives the member the role. Save replaces the whole list.
 */
export function AlertSignUpCard() {
  const { data: roleList } = useDiscordRoles()
  const nameOf = useCallback(
    (roleId: string) => roleList?.roles.find((r) => r.id === roleId)?.name ?? '',
    [roleList],
  )

  const [data, setData] = useState<AlertSignUpSettings | null>(null)
  const [rows, setRows] = useState<Row[]>([])
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState<string | null>(null)
  const [problem, setProblem] = useState<string | null>(null)

  const load = useCallback(
    () =>
      api
        .alertSignUp()
        .then((next) => {
          setData(next)
          setRows(rowsOf(next))
          setError(null)
        })
        .catch((e: unknown) => setError(e instanceof ApiError ? e.message : 'Could not load the alert sign-up.')),
    [],
  )

  useEffect(() => {
    void load()
  }, [load])

  if (error || !data) {
    return (
      <SettingsCard title="Alert sign-up">
        <EmptyRow className="px-0" tone={error ? 'danger' : 'loading'} onTryAgain={load}>{error}</EmptyRow>
      </SettingsCard>
    )
  }

  const unsaved = JSON.stringify(inputOf(rows)) !== JSON.stringify(data.alerts.map((a) => ({ name: a.name, roleId: a.roleId })))

  const editRow = (key: number, patch: Partial<Row>) =>
    setRows((all) => all.map((r) => (r.key === key ? { ...r, ...patch } : r)))

  // Picking a role fills the name with the role's own, unless the name was typed by hand.
  const pickRole = (row: Row, roleId: string) => {
    const typedByHand = row.name !== '' && row.name !== nameOf(row.roleId)
    editRow(row.key, { roleId, name: typedByHand ? row.name : nameOf(roleId) })
  }

  const move = (index: number, by: -1 | 1) => {
    const next = [...rows]
    const [row] = next.splice(index, 1)
    next.splice(index + by, 0, row)
    setRows(next)
  }

  const save = () => {
    setBusy(true)
    setSaved(null)
    setProblem(null)

    api
      .saveAlertSignUp(inputOf(rows))
      .then((next) => {
        setData(next)
        setRows(rowsOf(next))
        setSaved('Saved.')
      })
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not save.'))
      .finally(() => setBusy(false))
  }

  return (
    <SettingsCard title="Alert sign-up" span={12}>
      {rows.length === 0 && <EmptyRow className="px-0">No alerts.</EmptyRow>}

      {rows.map((row, i) => (
        <div key={row.key} className="flex max-w-lg flex-col gap-3 rounded-sm border border-(length:--hairline) border-border p-3">
          <Field label="Name" value={row.name} maxLength={data.mostNameLength} onChange={(name) => editRow(row.key, { name })} />
          <RolePicker
            label="Role"
            value={row.roleId}
            onChange={(roleId) => pickRole(row, roleId)}
            allowNone={false}
            needsAssign
            hideDangerous
            exclude={rows.filter((r) => r.key !== row.key && r.roleId).map((r) => r.roleId)}
          />
          <div className="flex items-center gap-1">
            <Button type="button" variant="ghost" size="icon-sm" disabled={i === 0} onClick={() => move(i, -1)}>
              <ArrowUp className="size-4" />
              <span className="sr-only">Move up</span>
            </Button>
            <Button
              type="button"
              variant="ghost"
              size="icon-sm"
              disabled={i === rows.length - 1}
              onClick={() => move(i, 1)}
            >
              <ArrowDown className="size-4" />
              <span className="sr-only">Move down</span>
            </Button>
            <Button
              type="button"
              variant="ghost"
              size="icon-sm"
              onClick={() => setRows((all) => all.filter((r) => r.key !== row.key))}
            >
              <Trash2 className="size-4" />
              <span className="sr-only">Remove</span>
            </Button>
          </div>
        </div>
      ))}

      <div>
        <Button
          type="button"
          variant="outline"
          size="sm"
          disabled={rows.length >= data.mostAlerts}
          onClick={() => setRows([...rows, newRow()])}
        >
          <Plus className="size-4" />
          Add alert
        </Button>
      </div>

      <div className="flex flex-wrap items-center gap-2">
        <Button type="button" size="xs" onClick={save} disabled={busy || !unsaved}>
          {busy ? 'Saving…' : 'Save'}
        </Button>
        <Outcome tone="ok">{saved}</Outcome>
        <Outcome tone="problem">{problem}</Outcome>
      </div>
    </SettingsCard>
  )
}
