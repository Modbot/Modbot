import { useCallback, useEffect, useState } from 'react'
import { Trash2 } from 'lucide-react'
import { Picker } from '@/components/discord/Picker'
import { RolePicker } from '@/components/discord/RolePicker'
import { EmptyRow } from '@/components/PanelGrid'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import {
  api,
  ApiError,
  type DiscordSyncSettings,
  type OutOfStep,
  type PlannedChange,
  type RolePair,
  type SyncPreview,
} from '@/lib/api'
import { ConfirmButton, Fact, Field, Outcome, Switch } from '../fields'
import { SettingsCard } from '../SettingsCard'
import { dateTime } from '@/components/charts/format'

const DECIDES = [
  { id: 'vrchat', label: 'VRChat' },
  { id: 'discord', label: 'Discord' },
  { id: 'nobody', label: 'Nobody' },
]

const BAN_ACTIONS = [
  { id: 'ban', label: 'Ban them in Discord' },
  { id: 'remove', label: 'Remove them from the server' },
]

/** Settings → Discord → Role and ban sync (M5 §3, §4). */
export function SyncCard() {
  const [data, setData] = useState<DiscordSyncSettings | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(
    () =>
      api
        .discordSync()
        .then((next) => {
          setData(next)
          setError(null)
        })
        .catch((e: unknown) => setError(e instanceof ApiError ? e.message : 'Could not load the sync settings.')),
    [],
  )

  useEffect(() => {
    void load()
  }, [load])

  if (error || !data) {
    return (
      <SettingsCard title="Role and ban sync">
        <EmptyRow className="px-0" tone={error ? 'danger' : 'loading'} onTryAgain={load}>{error}</EmptyRow>
      </SettingsCard>
    )
  }

  return <SyncForm settings={data} onSaved={setData} />
}

function SyncForm({
  settings,
  onSaved,
}: {
  settings: DiscordSyncSettings
  onSaved: (next: DiscordSyncSettings) => void
}) {
  const [roleSyncOn, setRoleSyncOn] = useState(settings.roleSyncOn)
  const [toDiscord, setToDiscord] = useState(settings.banSyncToDiscord)
  const [toVRChat, setToVRChat] = useState(settings.banSyncToVRChat)
  const [fromBots, setFromBots] = useState(settings.banSyncFromBots)
  const [banCopyAction, setBanCopyAction] = useState(settings.banCopyAction)

  const [busy, setBusy] = useState(false)
  const [saved, setSaved] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const [preview, setPreview] = useState<SyncPreview | null>(null)
  const [outOfStep, setOutOfStep] = useState<OutOfStep | null>(null)
  // "Copy what is different" bans, unbans and removes on both platforms, so its first press only
  // shows what would change, and a second, red one copies it (settings review 2026-09-27 §4).
  const [copying, setCopying] = useState(false)

  const after = (next: DiscordSyncSettings) => {
    onSaved(next)
    setRoleSyncOn(next.roleSyncOn)
    setToDiscord(next.banSyncToDiscord)
    setToVRChat(next.banSyncToVRChat)
    setFromBots(next.banSyncFromBots)
    setBanCopyAction(next.banCopyAction)
  }

  const run = (work: () => Promise<DiscordSyncSettings>, showSaved = true) => {
    setBusy(true)
    setSaved(false)
    setProblem(null)

    work()
      .then((next) => {
        after(next)
        if (showSaved) setSaved(true)
      })
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not save.'))
      .finally(() => setBusy(false))
  }

  const look = (apply: boolean) => {
    setBusy(true)
    setSaved(false)
    setProblem(null)
    setPreview(null)
    setOutOfStep(null)

    ;(apply ? api.runDiscordSync() : api.previewDiscordSync())
      .then(setPreview)
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not work out what would change.'))
      .finally(() => setBusy(false))
  }

  const lookOutOfStep = () => {
    setBusy(true)
    setSaved(false)
    setProblem(null)
    setPreview(null)
    setOutOfStep(null)

    api
      .outOfStep()
      .then(setOutOfStep)
      .catch((e: unknown) => setProblem(e instanceof ApiError ? e.message : 'Could not work out who is out of step.'))
      .finally(() => setBusy(false))
  }

  return (
    <SettingsCard
      title="Role and ban sync"
      footer={
        <>
          <Button
            type="button"
            size="xs"
            disabled={busy}
            onClick={() =>
              run(() =>
                api.setDiscordSync({
                  roleSyncOn,
                  banSyncToDiscord: toDiscord,
                  banSyncToVRChat: toVRChat,
                  banSyncFromBots: fromBots,
                  banCopyAction,
                }),
              )
            }
          >
            {busy ? 'Saving…' : 'Save sync'}
          </Button>
          <Button type="button" size="xs" variant="outline" disabled={busy} onClick={() => look(false)}>
            Show what would change
          </Button>
          <Button type="button" size="xs" variant="outline" disabled={busy} onClick={lookOutOfStep}>
            Show who is out of step
          </Button>
          {copying ? (
            <>
              <Button
                type="button"
                size="xs"
                variant="destructive"
                disabled={busy}
                onClick={() => {
                  setCopying(false)
                  look(true)
                }}
              >
                Copy it
              </Button>
              <Button type="button" size="xs" variant="ghost" onClick={() => setCopying(false)}>
                Cancel
              </Button>
            </>
          ) : (
            <Button
              type="button"
              size="xs"
              variant="outline"
              disabled={busy}
              onClick={() => {
                setCopying(true)
                look(false)
              }}
            >
              Copy what is different
            </Button>
          )}
          <Outcome tone="ok">{saved && 'Saved.'}</Outcome>
          <Outcome tone="problem">{problem}</Outcome>
        </>
      }
    >
      <div className="grid gap-3 sm:grid-cols-3">
        <Fact label="Roles last checked" value={when(settings.rolesRanAt)} mono={!!settings.rolesRanAt} />
        <Fact label="Bans last checked" value={when(settings.bansReadAt)} mono={!!settings.bansReadAt} />
        <Fact label="Bot in Discord" value={permissions(settings)} />
      </div>

      <Outcome tone="problem">{settings.rolesProblem}</Outcome>
      <Outcome tone="problem">{settings.bansProblem}</Outcome>

      <div className="flex max-w-lg flex-col gap-3">
        <Switch checked={roleSyncOn} onChange={setRoleSyncOn}>
          Keep paired roles in step
        </Switch>
        <Switch checked={toDiscord} onChange={setToDiscord}>
          Copy group bans into Discord
        </Switch>
        {toDiscord && (
          <Picker
            label="A group ban does this in Discord"
            value={banCopyAction}
            onChange={setBanCopyAction}
            groups={[{ heading: null, options: BAN_ACTIONS.map((o) => ({ ...o, marks: [] })) }]}
            current={{ label: BAN_ACTIONS.find((o) => o.id === banCopyAction)?.label ?? banCopyAction, marks: [] }}
            allowNone={false}
            error={null}
          />
        )}
        <Switch checked={toVRChat} onChange={setToVRChat}>
          Copy Discord bans into the group
        </Switch>
        {toVRChat && (
          <Switch checked={fromBots} onChange={setFromBots}>
            Copy bans made by other bots
          </Switch>
        )}
      </div>

      <Pairs settings={settings} busy={busy} onChanged={after} onProblem={setProblem} />

      {preview && <Preview preview={preview} />}
      {outOfStep && <OutOfStepList outOfStep={outOfStep} />}
    </SettingsCard>
  )
}

function Pairs({
  settings,
  busy,
  onChanged,
  onProblem,
}: {
  settings: DiscordSyncSettings
  busy: boolean
  onChanged: (next: DiscordSyncSettings) => void
  onProblem: (problem: string | null) => void
}) {
  const [vrChatRoleId, setVRChatRoleId] = useState('')
  const [discordRoleId, setDiscordRoleId] = useState('')
  const [decides, setDecides] = useState('nobody')
  const [rank, setRank] = useState('')

  const act = (work: () => Promise<DiscordSyncSettings>) => {
    onProblem(null)
    work()
      .then(onChanged)
      .catch((e: unknown) => onProblem(e instanceof ApiError ? e.message : 'Could not change the pair.'))
  }

  const groupRoles = [
    { heading: null, options: settings.groupRoles.map((r) => ({ id: r.id, label: r.name, keywords: r.id, marks: [] })) },
  ]

  return (
    <div className="flex flex-col gap-3">
      <h4 className="font-medium" style={{ fontSize: 'var(--text-small)' }}>
        Paired roles
      </h4>

      {settings.pairs.length > 0 && (
        <ul className="flex flex-col border-y border-y-(length:--hairline)">
          {settings.pairs.map((pair) => (
            <PairRow
              key={pair.id}
              pair={pair}
              busy={busy}
              onSave={(body) => act(() => api.setRolePair(pair.id, body))}
              onDelete={() => act(() => api.deleteRolePair(pair.id))}
            />
          ))}
        </ul>
      )}

      <div className="flex max-w-lg flex-col gap-3">
        <Picker
          label="Group role"
          value={vrChatRoleId}
          onChange={setVRChatRoleId}
          groups={groupRoles}
          current={
            vrChatRoleId
              ? { label: settings.groupRoles.find((r) => r.id === vrChatRoleId)?.name ?? vrChatRoleId, marks: [] }
              : null
          }
          allowNone
          error={null}
        />
        <RolePicker label="Discord role" value={discordRoleId} onChange={setDiscordRoleId} needsAssign />
        <Field label="Rank" value={rank} onChange={setRank} maxLength={60} placeholder="" />
        <Picker
          label="Who decides"
          value={decides}
          onChange={setDecides}
          groups={[{ heading: null, options: DECIDES.map((o) => ({ ...o, marks: [] })) }]}
          current={{ label: DECIDES.find((o) => o.id === decides)?.label ?? decides, marks: [] }}
          allowNone={false}
          error={null}
        />
        <div>
          <Button
            type="button"
            size="sm"
            variant="outline"
            disabled={busy || !vrChatRoleId || !discordRoleId}
            onClick={() => {
              act(() => api.addRolePair({ vrChatRoleId, discordRoleId, decides, enabled: true, rank }))
              setVRChatRoleId('')
              setDiscordRoleId('')
              setRank('')
            }}
          >
            Pair these roles
          </Button>
        </div>
      </div>
    </div>
  )
}

function PairRow({
  pair,
  busy,
  onSave,
  onDelete,
}: {
  pair: RolePair
  busy: boolean
  onSave: (body: {
    vrChatRoleId: string
    discordRoleId: string
    decides: string
    enabled: boolean
    rank: string | null
  }) => void
  onDelete: () => void
}) {
  const body = (changes: Partial<RolePair>) => ({
    vrChatRoleId: pair.vrChatRoleId,
    discordRoleId: pair.discordRoleId,
    decides: changes.decides ?? pair.decides,
    enabled: changes.enabled ?? pair.enabled,
    rank: changes.rank === undefined ? pair.rank : changes.rank,
  })

  return (
    <li className="flex flex-wrap items-center gap-3 border-b border-b-(length:--hairline) py-2 last:border-0">
      <span className="min-w-0 flex-1 truncate" style={{ fontSize: 'var(--text-small)' }}>
        {pair.vrChatRoleName ?? pair.vrChatRoleId} → {pair.discordRoleName ?? pair.discordRoleId}
      </span>

      <Input
        key={pair.rank ?? ''}
        aria-label="Rank"
        placeholder="Rank"
        maxLength={60}
        className="w-36"
        defaultValue={pair.rank ?? ''}
        disabled={busy}
        onBlur={(e) => {
          const rank = e.target.value.trim()
          if (rank !== (pair.rank ?? '')) onSave(body({ rank: rank || null }))
        }}
      />

      <Picker
        label="Who decides"
        value={pair.decides}
        onChange={(decides) => onSave(body({ decides }))}
        groups={[{ heading: null, options: DECIDES.map((o) => ({ ...o, marks: [] })) }]}
        current={{ label: DECIDES.find((o) => o.id === pair.decides)?.label ?? pair.decides, marks: [] }}
        allowNone={false}
        error={null}
        disabled={busy}
      />

      <Switch checked={pair.enabled} onChange={(enabled) => onSave(body({ enabled }))}>
        On
      </Switch>

      <ConfirmButton size="sm" disabled={busy} onConfirm={onDelete} confirm="Remove">
        <Trash2 className="size-4" />
        <span className="sr-only">Remove pair</span>
      </ConfirmButton>

      <Outcome tone="problem">{pair.problem}</Outcome>
      {!pair.botCanAssign && <Outcome tone="problem">The bot cannot assign that Discord role.</Outcome>}
    </li>
  )
}

function Preview({ preview }: { preview: SyncPreview }) {
  return (
    <div className="flex flex-col gap-2">
      <Fact label="Changes found" value={preview.total.toString()} mono />
      <Outcome tone="problem">{preview.problem}</Outcome>
      {preview.changes.length > 0 && (
        <ul className="flex max-h-80 flex-col gap-1 overflow-y-auto">
          {preview.changes.map((change, index) => (
            <li key={index} style={{ fontSize: 'var(--text-small)' }}>
              {line(change)}
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}

function OutOfStepList({ outOfStep }: { outOfStep: OutOfStep }) {
  if (outOfStep.ranks.length === 0) return <Fact label="Out of step" value="Nobody" />

  return (
    <div className="flex flex-col gap-3">
      <Fact label="Out of step" value={outOfStep.total.toString()} mono />
      {outOfStep.ranks.map((group) => (
        <div key={group.rank ?? ''} className="flex flex-col gap-1">
          <h4 className="font-medium" style={{ fontSize: 'var(--text-small)' }}>
            {group.rank ?? 'No rank'}
          </h4>
          <ul className="flex max-h-80 flex-col gap-1 overflow-y-auto">
            {group.members.map((member, index) => (
              <li key={index} style={{ fontSize: 'var(--text-small)' }}>
                {member.name ?? member.vrChatUserId ?? member.discordUserId ?? 'Somebody'} —{' '}
                {member.heldIn === 'vrchat'
                  ? `${member.vrChatRoleName ?? 'the group role'} in the group, not in Discord`
                  : `${member.discordRoleName ?? 'the Discord role'} in Discord, not in the group`}
                {member.groupOwner && ' — Group owner'}
              </li>
            ))}
          </ul>
        </div>
      ))}
    </div>
  )
}

function line(change: PlannedChange): string {
  const who = change.name ?? change.vrChatUserId ?? change.discordUserId ?? 'Somebody'
  const where = change.platform === 'discord' ? 'Discord' : 'the group'
  const role = change.roleName ?? 'a paired role'

  if (change.groupOwner) return `${who} — ${role} — Group owner`

  switch (change.what) {
    case 'ban':
      return `${who} — ban in ${where}`
    case 'unban':
      return `${who} — unban in ${where}`
    case 'remove':
      return `${who} — remove from ${where}`
    case 'role-given':
      return `${who} — give ${role} in ${where}`
    case 'role-taken':
      return `${who} — take away ${role} in ${where}`
    default:
      return `${who} — ${change.why}`
  }
}

function permissions(settings: DiscordSyncSettings): string {
  const held = [
    settings.botCanManageRoles ? 'Manage Roles' : null,
    settings.botCanBanMembers ? 'Ban Members' : null,
    settings.botCanRemoveMembers ? 'Kick Members' : null,
  ].filter(Boolean)

  return held.length ? held.join(', ') : 'None of Manage Roles, Ban Members or Kick Members'
}

function when(at: string | null): string {
  return at ? dateTime(at) : 'Never'
}
