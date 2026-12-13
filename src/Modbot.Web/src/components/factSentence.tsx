import { AccountLink, PersonLink, InstanceLink, WorldLink } from '@/components/facts'
import { ChevronRight } from 'lucide-react'
import { JsonView } from '@/components/JsonView'
import { TrustRankBadge } from '@/components/TrustRankBadge'
import type { AuditEntry } from '@/lib/api'
import { followLink } from '@/lib/router'
import { openPersonVersion } from '@/lib/subject'
import { titleOf } from '@/lib/calendar'
import { avatarWorn,timeInInstance } from '@/lib/factDetails'
import { dateTimeWithWeekday, duration, lengthOfTime, timeOfDay } from '@/lib/format'
import { countReadings, withPlainNames } from '@/lib/groupDetails'
import { vrchatMedia } from '@/lib/vrchatMedia'
import { VRCHAT_PERMISSIONS } from '@/lib/vrchatPermissions'

/**
 * Every fact, as a sentence naming who did what to whom and where.
 *
 * A log row that reads `vrchat.group.instance.kick` is a row a volunteer moderator cannot use. It
 * should read *Mira kicked Ada out of The Black Cat #39047* — with every name in it clickable,
 * opening the person or the instance. The world's name and VRChat's number are one link, the way
 * VRChat shows an instance in game; a world Modbot has not read yet is named by its id.
 *
 * ## Written at read time, never stored
 *
 * Nothing here is ever written back to a fact. Facts are append-only and never mutated
 * (foundation §5.2), and they do not need to be: the audit-log producer already keeps VRChat's
 * whole entry in the payload — `auditEntryId`, `eventType`, `groupId`, `actorId`,
 * `actorDisplayName`, `targetId`, `createdAt`, `description` and the entire `auditData` node —
 * and an event Modbot had no name for is stored as `modbot.unrecognised` with VRChat's own word
 * kept in `typeRaw`.
 *
 * So this reads `type`, `typeRaw` and `data`, in that order of preference, and **the moment a
 * sentence is written here, every row ever recorded reads correctly.** That is the catch-up: no
 * job to run, no rows rewritten, nothing to schedule. Adding a sentence below improves the whole
 * of recorded history the next time somebody opens the page.
 *
 * ## A second copy for the VR companion
 *
 * The companion's live feed sends moderation events with the sentence already written, as plain
 * text, by `src/Modbot.Api/Features/Audit/AuditSentence.cs`. That copy covers the types in
 * `InstanceAudit.PeopleTypes` and uses these same words. Change one of those sentences here and
 * change it there too, and the other way round.
 *
 * Two limits worth stating rather than papering over:
 *
 * - A sentence can only say what the payload captured. Where a field was never kept, the sentence
 *   is thinner for old rows and cannot be made fuller — VRChat's audit log ages out, so the entry
 *   cannot be fetched again. Fixing the producer fixes it going forward only.
 * - Counting a newly-understood type towards a chart is a different thing and is not done here.
 *   The daily totals are recomputable from facts (§5.2), which is the path for that.
 *
 * ## Keyed on `typeRaw` as well as `type`
 *
 * A fact written before Modbot knew a word has `type` `modbot.unrecognised` and the source's own
 * word in `typeRaw`. Looking the word up here means such a row starts reading properly as soon as
 * a sentence exists for it, with the stored row untouched. Until then it says so plainly and
 * shows the raw event, so a moderator can still read what happened.
 */
export function FactSentence({ entry }: { entry: AuditEntry }) {
  const write = SENTENCES[entry.type] ?? (entry.typeRaw ? RAW[entry.typeRaw] : undefined)

  return (
    <>
      {write ? write(parts(entry)) : fallback(parts(entry))}
      <RecordLinks entry={entry} />
    </>
  )
}

/**
 * The record a fact leads to, after its sentence: a ban's case file, a flag's review.
 *
 * The server says which (`caseFileId`, `reviewId`) and leaves them out for somebody who may not
 * open them. A decision shown once with its other facts inside it (a ban pressed in Modbot, and
 * VRChat's record of it) may have the case file on either fact, so the linked ones are asked too.
 */
function RecordLinks({ entry }: { entry: AuditEntry }) {
  const caseFile = entry.caseFileId ?? entry.linked?.find((fact) => fact.caseFileId)?.caseFileId
  const review = entry.reviewId ?? entry.linked?.find((fact) => fact.reviewId)?.reviewId

  if (!caseFile && !review) return null

  return (
    <>
      {caseFile && <RecordLink to={`/cases/${encodeURIComponent(caseFile)}`}>Case file</RecordLink>}
      {review && <RecordLink to={`/reviews?review=${encodeURIComponent(review)}`}>Review</RecordLink>}
    </>
  )
}

function RecordLink({ to, children }: { to: string; children: React.ReactNode }) {
  return (
    <a
      href={to}
      onClick={followLink(to)}
      className="ml-2 text-link underline-offset-2 hover:underline focus-visible:outline-2 focus-visible:outline-ring"
    >
      {children}
    </a>
  )
}

// ── The pieces a sentence is assembled from ────────────────────────────────────────────────────

type Parts = {
  entry: AuditEntry
  /** The thing the fact is about, clickable when Modbot knows what it is. */
  subject: React.ReactNode
  /** Who did it, or "somebody" when the source named nobody. */
  actor: React.ReactNode
  /** True when the source named an actor — for sentences that read better in the passive without one. */
  hasActor: boolean
  world: React.ReactNode
  instance: React.ReactNode
  /**
   * Where it happened, as one link: "The Black Cat #39047" when the fact names an instance, the
   * world alone when it only names a world, null when it names neither.
   */
  place: React.ReactNode
  text: (key: string) => string | null
  changed: [string, { old?: unknown; new?: unknown; secret?: boolean }][]
}

/**
 * A thing by name, or the kind of thing when Modbot never learned its name.
 *
 * "the Discord role “Moderator”" when the name is there, "a Discord role" when it is not. Dropping a
 * placeholder into the sentence instead gives "the Discord role a role", which is not a sentence:
 * a name that is missing changes the shape of the clause around it, not just the word in the hole.
 */
function named(name: string | null | undefined, kind: string): React.ReactNode {
  return name ? <>the {kind} “{name}”</> : `a ${kind}`
}

/** "added", "changed", "deleted" or "moved", as the Terms and rules facts record it; anything else reads "changed". */
function doneTo(action: string | null): string {
  return action === 'added' || action === 'deleted' || action === 'moved' ? action : 'changed'
}

/**
 * A Discord voice channel by name, or the general phrase when Modbot never learned it.
 *
 * Channels are named with a leading hash by everyone who uses Discord, so the name carries its own
 * punctuation and needs no word in front of it.
 */
function voice(name: string | null | undefined): React.ReactNode {
  return name ? <>the Discord voice channel {name}</> : 'a Discord voice channel'
}

/** A count in the payload, written out, or the given word when there is none. */
function howMany(p: Parts, otherwise: string): string {
  const value = p.entry.data?.['count']
  return typeof value === 'number' ? value.toLocaleString() : otherwise
}

function parts(entry: AuditEntry): Parts {
  const text = (key: string) => {
    const value = entry.data?.[key]
    return typeof value === 'string' && value.length > 0 ? value : null
  }

  const world = entry.worldId ? <WorldLink id={entry.worldId} name={entry.worldName} /> : null
  const instance = entry.instanceId ? (
    <InstanceLink
      modbotInstanceId={entry.modbotInstanceId}
      worldId={entry.worldId}
      worldName={entry.worldName}
      number={entry.instanceId}
      name={entry.instanceName}
    />
  ) : null

  return {
    entry,
    subject: <Subject entry={entry} />,
    actor: entry.actorId ? (
      <>
        <PersonLink platform={entry.actorPlatform} id={entry.actorId} name={entry.actorName} />
        <TrustRankBadge rank={entry.actorTrustRank} className="ml-1 align-middle" />
      </>
    ) : (
      <span className="text-muted-foreground">Somebody</span>
    ),
    hasActor: entry.actorId !== null,
    world,
    instance,
    place: instance ?? world,
    text,
    changed: changedFields(entry),
  }
}

/**
 * The subject, clickable according to what it is.
 *
 * A person opens their popup; an instance opens that instance; a world, a group, a role and everything
 * else are shown as text, because opening a popup on an id Modbot knows nothing about would be a
 * dead end dressed up as a link.
 */
function Subject({ entry }: { entry: AuditEntry }) {
  if (entry.subjectKind === 'Person')
    return (
      <>
        <PersonLink platform={entry.subjectPlatform} id={entry.subjectId} name={entry.subjectName} />
        <TrustRankBadge rank={entry.subjectTrustRank} className="ml-1 align-middle" />
      </>
    )

  if (entry.subjectKind === 'Instance')
    return entry.instanceId ? (
      <InstanceLink
        modbotInstanceId={entry.modbotInstanceId}
        worldId={entry.worldId}
        worldName={entry.worldName}
        number={entry.instanceId}
        name={entry.instanceName}
      />
    ) : (
      <Id value={entry.subjectId} />
    )

  // A Modbot account opens the person popup of whoever holds it, the same popup their VRChat name
  // opens: one human being, whichever of their accounts the fact happened to name.
  if (entry.subjectKind === 'Account')
    return <AccountLink id={entry.subjectId} name={entry.subjectName} />

  if (entry.subjectKind === 'Group') return <span className="font-medium">the group</span>

  return <Id value={entry.subjectId} />
}

/** An id nothing is known about. Shown verbatim, shortened, with the whole of it on hover. */
function Id({ value }: { value: string }) {
  return (
    <span className="font-mono text-muted-foreground" title={value}>
      {value.length > 24 ? `${value.slice(0, 24)}…` : value}
    </span>
  )
}

/** A field value from a `{old, new}` pair, as short readable text. */
function shown(value: unknown): string {
  if (value === null || value === undefined || value === '') return 'nothing'
  if (typeof value === 'boolean') return value ? 'yes' : 'no'
  if (typeof value === 'object') return JSON.stringify(value)
  return String(value)
}

/** "member count" out of "MemberCount" or "memberCount" — the field, said the way a person would. */
function fieldName(key: string): string {
  const spaced = key
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .replace(/[_-]+/g, ' ')
    .toLowerCase()
    .trim()

  return spaced || key
}

/**
 * Fields a source changes as a side effect of any edit: who last touched it, and when. They say
 * nothing about what the edit was, so they are left out of the sentence. The row's details still
 * hold them.
 */
const BOOKKEEPING_FIELDS = new Set(['lastupdatedbyuserid', 'updatedat', 'createdat', 'lastpostcreatedat', 'id', 'groupid'])

function changedFields(entry: AuditEntry): [string, { old?: unknown; new?: unknown; secret?: boolean }][] {
  const changed = entry.data?.['changed']
  if (!changed || typeof changed !== 'object') return []

  return Object.entries(changed as Record<string, { old?: unknown; new?: unknown; secret?: boolean }>).filter(
    ([key]) => !BOOKKEEPING_FIELDS.has(key.toLowerCase()),
  )
}

/**
 * ": name from The Black Cat to The Red Cat; color from #FF0000 to #00FF00" — the diff the
 * producers all record the same way.
 *
 * Each field is said with what it was and what it became, so the row answers "what changed" on
 * its own. Past a handful of fields the sentence would stop being one, so only their names are
 * listed then, and the whole diff is a click away in the row's details.
 */
function Changed({ changed }: { changed: Parts['changed'] }) {
  const single = changed.filter(([key, pair]) => !isListChange(pair) && !(key in PICTURE_FIELDS))
  const pictures = pictureChanges(changed)
  const phrases = [
    ...single.map(([key, pair]) => changePhrase(key, pair)),
    ...pictures.map((p) => picturePhrase(p)),
  ]
  if (phrases.length === 0) return null

  if (phrases.length > 4)
    return <>: {list([...single.map(([key]) => fieldName(key)), ...pictures.map((p) => p.word)])} changed</>

  return <>: {phrases.join('; ')}</>
}

/**
 * Fields holding a picture's address, by what a person calls the picture. An address says nothing
 * to a moderator, so these are said as "new icon" and drawn under the sentence instead.
 *
 * VRChat changes an avatar's full picture and its thumbnail together; both are "the avatar
 * picture", said once, and the thumbnail is the one drawn because it is the smaller file.
 */
const PICTURE_FIELDS: Record<string, { word: string; wide?: boolean; rank: number }> = {
  profilePicOverride: { word: 'profile picture', rank: 0 },
  profilePicOverrideThumbnail: { word: 'profile picture', rank: 1 },
  currentAvatarThumbnailImageUrl: { word: 'avatar picture', rank: 0 },
  currentAvatarImageUrl: { word: 'avatar picture', rank: 1 },
  iconUrl: { word: 'icon', rank: 0 },
  bannerUrl: { word: 'banner', wide: true, rank: 0 },
  thumbnailImageUrl: { word: 'picture', rank: 0 },
  imageUrl: { word: 'picture', rank: 1 },
}

type PictureChange = { word: string; wide: boolean; old: string | null; new: string | null }

/** One entry per picture that changed, however many of its fields did. */
function pictureChanges(changed: Parts['changed']): PictureChange[] {
  const byWord = new Map<string, PictureChange & { rank: number }>()

  for (const [key, pair] of changed) {
    const field = PICTURE_FIELDS[key]
    if (!field) continue

    const seen = byWord.get(field.word)
    if (seen && seen.rank <= field.rank) continue

    byWord.set(field.word, {
      word: field.word,
      wide: field.wide ?? false,
      rank: field.rank,
      old: typeof pair.old === 'string' && pair.old ? pair.old : null,
      new: typeof pair.new === 'string' && pair.new ? pair.new : null,
    })
  }

  return [...byWord.values()]
}

function picturePhrase(p: PictureChange): string {
  if (!p.new) return `${p.word} removed`
  if (!p.old) return `${p.word} added`
  return `new ${p.word}`
}

/** The pictures that changed, before and after, each on a line of its own under the sentence. */
function ChangedPictures({ changed }: { changed: Parts['changed'] }) {
  const pictures = pictureChanges(changed)
  if (pictures.length === 0) return null

  return (
    <>
      {pictures.map((p) => (
        <span key={p.word} className="mt-1 flex items-center gap-2">
          <Picture url={p.old} wide={p.wide} />
          <span aria-hidden className="text-muted-foreground">
            →
          </span>
          <Picture url={p.new} wide={p.wide} />
        </span>
      ))}
    </>
  )
}

/**
 * One side of a picture change. A picture VRChat no longer serves -- an old one usually is not --
 * is drawn as an empty box rather than a broken image.
 */
function Picture({ url, wide }: { url: string | null; wide: boolean }) {
  const size = wide ? 'h-10 w-[7.5rem]' : 'size-10'
  const src = vrchatMedia(url)

  if (!src) return <span className={`${size} inline-block shrink-0 bg-muted`} />

  return (
    <img
      src={src}
      alt=""
      loading="lazy"
      referrerPolicy="no-referrer"
      className={`${size} shrink-0 bg-muted object-cover`}
      onError={(e) => {
        e.currentTarget.style.visibility = 'hidden'
      }}
    />
  )
}

/** A field whose value is a list, like a role's permissions or a person's tags. */
function isListChange(pair: { old?: unknown; new?: unknown }): boolean {
  return Array.isArray(pair.old) || Array.isArray(pair.new)
}

/**
 * The lists that changed, each on a line of its own after the sentence: "Gave it: …" and "Took
 * away: …" for permissions, "Added to tags: …" for anything else.
 *
 * A list is said as what was added and removed, never as its before and after: cut short they read
 * the same, and a whole list is not a sentence. The same two lines a Discord role edit reads, so a
 * role reads the same whichever platform it is on.
 */
function ChangedLists({ changed }: { changed: Parts['changed'] }) {
  return (
    <>
      <ChangedPictures changed={changed} />
      {changed
        .filter(([, pair]) => isListChange(pair))
        .map(([key, pair]) => {
          const permissionList = /permissions/i.test(key)
          const item = permissionList ? permissionLabel : listItem
          const was = (Array.isArray(pair.old) ? pair.old : []).map(item)
          const now = (Array.isArray(pair.new) ? pair.new : []).map(item)
          const added = now.filter((v) => !was.includes(v))
          const removed = was.filter((v) => !now.includes(v))
          const field = fieldName(key)

          if (added.length === 0 && removed.length === 0)
            return (
              <span key={key} className="block">
                {field.charAt(0).toUpperCase()}
                {field.slice(1)} put in a different order.
              </span>
            )

          return (
            <span key={key} className="contents">
              <Bullets heading={permissionList ? 'Gave it' : `Added to ${field}`} items={added} />
              <Bullets heading={permissionList ? 'Took away' : `Removed from ${field}`} items={removed} />
            </span>
          )
        })}
    </>
  )
}

/**
 * A bulleted heading, then one entry to an indented bullet under it. A list read as a sentence
 * ("A, B, C and D") is hard to run an eye down; bullets are not.
 *
 * Spans shown as list items rather than a `<ul>`, because a sentence also sits inside a
 * `<summary>`, which may only hold inline content.
 */
function Bullets({ heading, items }: { heading: string; items: string[] }) {
  if (items.length === 0) return null

  return (
    <span className="mt-1 ml-5 list-item list-disc">
      {heading}:
      {items.map((item) => (
        <span key={item} className="ml-5 list-item list-[circle]">
          {item}
        </span>
      ))}
    </span>
  )
}

/** The Bluesky profile's picture and banner, which a settings change holds as the picture's id. */
const BLUESKY_PICTURE_IDS = new Set(['profilePicture', 'profileBanner'])

/**
 * One field's change, for a field holding a single value.
 */
function changePhrase(key: string, pair: { old?: unknown; new?: unknown; secret?: boolean }): string {
  const field = fieldName(key)

  // A key or a secret: the entry says it changed and never holds either value.
  if (pair.secret) return `${field} changed`

  const was = nameOf(pair.old)
  const now = nameOf(pair.new)

  // Too long to say whole, and cut short the two sides of a bio edit usually read the same. Said
  // as what happened instead; the row's details hold both in full. A Bluesky picture is only an
  // id, which says nothing, so it is said that way as well.
  if (
    BLUESKY_PICTURE_IDS.has(key) ||
    (typeof was === 'string' && was.length > 60) ||
    (typeof now === 'string' && now.length > 60)
  ) {
    if (empty(now)) return `${field} removed`
    if (empty(was)) return `${field} added`
    return `new ${field}`
  }

  const say = (side: unknown) => {
    const value = nameOf(side)
    return typeof value === 'string' && value && (NAMING_FIELD.test(key) || isNamedObject(side) || SENTENCE.test(value))
      ? `“${clipped(value)}”`
      : clipped(shown(value))
  }

  return `${field} from ${say(pair.old)} to ${say(pair.new)}`
}

/** A value that stands for something with a name -- a represented group, say -- as that name. */
function nameOf(value: unknown): unknown {
  return isNamedObject(value) ? value.name : value
}

function isNamedObject(value: unknown): value is { name: string } {
  return typeof value === 'object' && value !== null && typeof (value as { name?: unknown }).name === 'string'
}

function empty(value: unknown): boolean {
  return value === null || value === undefined || value === ''
}

/** Fields whose value is somebody's own words, quoted so they cannot run into the sentence. */
const NAMING_FIELD = /name|title|topic|description|bio|status|pronouns|rules/i

/**
 * A value that is a sentence of its own, ending in its own stop: quoted, so the stop that ends the
 * entry's sentence after it does not read as a second one (a Check's problem, say).
 */
const SENTENCE = /[.!?]$/

/** One entry of a changed list, said the way a person would: "new-member" as "new member". */
function listItem(value: unknown): string {
  return typeof value === 'string' ? fieldName(value) : JSON.stringify(value)
}

/** A permission from any platform's list, in the words its own settings use, or plain words. */
function permissionLabel(value: unknown): string {
  if (typeof value !== 'string') return JSON.stringify(value)

  const known = VRCHAT_PERMISSIONS[value] ?? DISCORD_PERMISSIONS[value]
  if (known) return known

  const spelled = fieldName(value)
  return `${spelled.charAt(0).toUpperCase()}${spelled.slice(1)}`
}

/** A value short enough to sit inside a sentence. */
function clipped(text: string): string {
  return text.length > 60 ? `${text.slice(0, 59)}…` : text
}

/** A quoted piece of somebody's own words. Rendered as text and never as markup. */
function Quoted({ value }: { value: string | null }) {
  return value ? <> “{value}”</> : null
}

/** An event's title in quotes; a draft may have none, and the app calls that "Untitled event". */
function QuotedEvent({ value }: { value: string | null }) {
  return <> “{titleOf(value)}”</>
}

/** Who wrote a Bluesky post:"Name (@handle)", or whichever of the two Bluesky gave. */
function blueskyAuthor(p: Parts): string {
  const name = p.text('displayName')
  const handle = p.text('handle')
  if (name && handle) return `${name} (@${handle})`
  return name ?? (handle ? `@${handle}` : 'Somebody')
}

/**
 * A reply, mention or quote on Bluesky: who, what they wrote and the link to the post. The link is
 * drawn only when it is a bsky.app one, because the payload is text from outside Modbot.
 */
function BlueskyPost({ p, did, answers }: { p: Parts; did: string; answers?: string | null }) {
  const link = p.text('link')
  return (
    <>
      {blueskyAuthor(p)} {did} on Bluesky
      <Quoted value={p.text('text')} />
      {answers ? <> (to “{answers}”)</> : null}.
      {link?.startsWith('https://bsky.app/') && (
        <a
          href={link}
          target="_blank"
          rel="noopener noreferrer"
          className="ml-2 text-link underline-offset-2 hover:underline focus-visible:outline-2 focus-visible:outline-ring"
        >
          View post
        </a>
      )}
    </>
  )
}

/** A post's site by its own name: Discord, VRChat, Bluesky. */
function siteName(network: string | null): string {
  if (network === 'discord') return 'Discord'
  if (network === 'vrchat') return 'VRChat'
  if (network === 'bluesky') return 'Bluesky'
  return network ?? 'a site'
}

/** The words "VRChat profile", opening the person at the version this fact recorded. */
function VersionLink({ entry }: { entry: AuditEntry }) {
  return (
    <button
      type="button"
      onClick={() => openPersonVersion(entry.subjectId, entry.id)}
      className="rounded-sm font-medium hover:underline focus-visible:outline-2 focus-visible:outline-ring"
      style={{ display: 'inline' }}
      title="The profile as it stood after this change"
    >
      VRChat profile
    </button>
  )
}

// ── The sentences ─────────────────────────────────────────────────────────────────────────────
//
// One per fact type. Where a clause depends on a payload field Modbot may not have kept, the
// clause is omitted rather than guessed at: a thinner true sentence beats a fuller invented one.

type Sentence = (p: Parts) => React.ReactNode

const SENTENCES: Record<string, Sentence> = {
  // ── VRChat: membership and moderation ───────────────────────────────────────────────────────
  'vrchat.group.member.join': (p) => <>{p.subject} joined the group.</>,
  'vrchat.group.member.leave': (p) => <>{p.subject} left the group.</>,

  'vrchat.group.member.ban': (p) =>
    p.hasActor ? <>{p.actor} banned {p.subject} from the group.</> : <>{p.subject} was banned from the group.</>,

  'vrchat.group.member.unban': (p) =>
    p.hasActor ? <>{p.actor} lifted the ban on {p.subject}.</> : <>The ban on {p.subject} was lifted.</>,

  'vrchat.group.member.remove': (p) =>
    p.hasActor ? <>{p.actor} removed {p.subject} from the group.</> : <>{p.subject} was removed from the group.</>,

  'vrchat.group.role.assign': (p) => (
    <>
      {p.actor} gave {p.subject} {named(p.text('roleName'), 'role')}.
    </>
  ),

  'vrchat.group.role.unassign': (p) => (
    <>
      {p.actor} took {named(p.text('roleName'), 'role')} away from {p.subject}.
    </>
  ),

  'vrchat.group.invite.create': (p) => <>{p.actor} invited {p.subject} to the group.</>,

  // Two writers. A person's edit reaches the audit log with their name and reads as they did it. The
  // group-info poll names nobody: what it saw is a reading, and a count that only ticked is said as
  // one rather than as somebody's edit.
  'vrchat.group.update': (p) => {
    const changed = withPlainNames(p.changed)
    const readings = p.hasActor ? null : countReadings(p.changed)

    if (readings) return <>{readings.join(' ')}</>

    // The first look at the group changed nothing: it is where the counts start from.
    if (!p.hasActor && changed.length === 0 && p.entry.data?.['baseline']) return <>Modbot first recorded the group's details.</>

    return (
      <>
        {p.hasActor ? <>{p.actor} changed the group's details</> : <>The group's details changed</>}
        <Changed changed={changed} />.
        <ChangedLists changed={changed} />
      </>
    )
  },

  'vrchat.group.members.snapshot': (p) => {
    const count = p.entry.data?.['memberCount']
    return (
      <>
        Modbot read the member list for the first time
        {typeof count === 'number' ? <>: {count.toLocaleString()} members</> : null}.
      </>
    )
  },

  'vrchat.group.bans.snapshot': (p) => {
    const count = p.entry.data?.['banCount'] ?? p.entry.data?.['memberCount']
    return (
      <>
        Modbot read the ban list for the first time
        {typeof count === 'number' ? <>: {count.toLocaleString()} people</> : null}.
      </>
    )
  },

  'vrchat.group.role.update': (p) => (
    <>
      {p.actor} changed {named(p.text('roleName'), 'role')}
      <Changed changed={p.changed} />.
      <ChangedLists changed={p.changed} />
    </>
  ),

  'vrchat.group.request.create': (p) => <>{p.subject} asked to join the group.</>,
  'vrchat.group.request.reject': (p) => <>{p.actor} turned down {p.subject}'s request to join.</>,
  'vrchat.group.request.block': (p) => <>{p.actor} blocked {p.subject} from asking to join.</>,

  'vrchat.group.post.create': (p) => (
    <>
      {p.actor} posted<Quoted value={p.text('title')} /> to the group.
    </>
  ),

  'vrchat.group.post.delete': (p) => (
    <>
      {p.actor} deleted the group post<Quoted value={p.text('title')} />.
    </>
  ),

  'vrchat.group.post.update': (p) => (
    <>
      {p.actor} changed the group post<Quoted value={p.text('title')} />.
    </>
  ),

  // ── VRChat: group instances ─────────────────────────────────────────────────────────────────
  'vrchat.group.instance.create': (p) => (
    <>
      {p.actor} opened {p.place ?? 'an instance'}
      {access(p.text('groupAccessType'))}.
    </>
  ),

  'vrchat.group.instance.close': (p) => <>{p.actor} closed {p.place ?? 'an instance'}.</>,

  // Modbot's own entry, for an instance nobody closed by hand: it emptied out and left the group's
  // list. Never "closed": that word is VRChat's, for a moderator who did it.
  'modbot.instance.end': (p) => <>{p.place ?? 'An instance'} ended on its own.</>,

  // A moderator pressed Open second instance on an alert; the entry's world and instance are the new one.
  'modbot.instance.second.open': (p) => (
    <>{p.actor} opened {p.place ?? 'a second instance'} because the first was full.</>
  ),

  'vrchat.group.instance.update': (p) => (
    <>
      {p.actor} changed {p.place ?? 'an instance'}
      <Changed changed={p.changed} />.
      <ChangedLists changed={p.changed} />
    </>
  ),

  'vrchat.group.instance.announcement': (p) => (
    <>
      {p.actor} announced<Quoted value={p.text('title')} /> in {p.place ?? 'an instance'}
      {p.text('message') ? <>: {p.text('message')}</> : null}.
    </>
  ),

  // The clause is there only when the kick was recorded with an answer, which needs a moderator's
  // companion to have been reporting that instance at the time. Most groups' kicks carry none, and
  // the sentence is the one it has always been.
  'vrchat.group.instance.kick': (p) => {
    const howLong = timeInInstance(p.entry.data)

    return (
      <>
        {p.actor} kicked {p.subject} out of {p.place ?? 'an instance'}
        {howLong ? ` ${howLong}` : ''}.
      </>
    )
  },

  'vrchat.group.instance.warn': (p) => (
    <>
      {p.actor} warned {p.subject} in {p.place ?? 'an instance'}.
    </>
  ),

  'vrchat.group.calendar-event.create': (p) => (
    <>
      {p.actor} created the calendar entry<Quoted value={p.text('title')} />.
    </>
  ),

  'vrchat.group.calendar-event.delete': (p) => (
    <>
      {p.actor} deleted the calendar entry<Quoted value={p.text('title')} />.
    </>
  ),

  'vrchat.group.calendar-event.series.update': (p) => (
    <>
      {p.actor} changed a repeating calendar entry<Changed changed={p.changed} />.
      <ChangedLists changed={p.changed} />
    </>
  ),

  'vrchat.group.calendar-event.series.delete': (p) => <>{p.actor} deleted a repeating calendar entry.</>,

  // ── VRChat: profiles ────────────────────────────────────────────────────────────────────────
  // "VRChat profile" opens the person on their Profile changes tab at this very version: the fact is
  // the snapshot, replayed by the server from the facts around it.
  'vrchat.user.profile.first-seen': (p) => (
    <>
      Modbot recorded {p.subject}'s <VersionLink entry={p.entry} /> for the first time.
    </>
  ),

  'vrchat.user.profile.changed': (p) => (
    <>
      {p.subject}'s <VersionLink entry={p.entry} /> changed<Changed changed={p.changed} />.
      <ChangedLists changed={p.changed} />
    </>
  ),

  'vrchat.user.profile.not-found': (p) => <>VRChat no longer has an account for {p.subject}.</>,
  'vrchat.user.age-verified': (p) => <>VRChat showed {p.subject} as 18+ verified.</>,

  'modbot.user-profile.age-flag.set': (p) => (
    <>
      {p.actor} marked {p.subject} as 18+ verified
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),

  'modbot.user-profile.age-flag.cleared': (p) => (
    <>
      {p.actor} cleared the 18+ verified mark on {p.subject}
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),

  // ── VRChat: presence, from a moderator's companion ─────────────────────────────────────
  'vrchat.instance.join': (p) => <>{p.subject} joined {p.place ?? 'an instance'}.</>,
  'vrchat.instance.leave': (p) => <>{p.subject} left {p.place ?? 'an instance'}.</>,

  'vrchat.instance.presence': (p) => (
    <>
      {p.subject} was already in {p.place ?? 'an instance'} when a moderator's client arrived.
    </>
  ),

  'vrchat.instance.client_here': (p) => (
    <>
      {p.subject} was in {p.place ?? 'an instance'} on another VRChat.
    </>
  ),

  'vrchat.instance.away': (p) => <>{p.subject} went away in {p.place ?? 'an instance'}.</>,
  'vrchat.instance.back': (p) => <>{p.subject} came back in {p.place ?? 'an instance'}.</>,

  // Only the clip's fingerprint reached the server; the clip is on that moderator's PC until
  // somebody attaches it to a case file, where the matched file says where it was saved.
  'vrchat.instance.clip-saved': (p) => (
    <>
      {p.subject} saved a clip in {p.place ?? 'an instance'} on their PC.
    </>
  ),

  // VRChat's log carries an avatar's display name and never an `avtr_…` id, so the name is all
  // there is to show and two avatars called the same thing cannot be told apart. A row recorded
  // before the name was kept, or one whose log line could not be split against the roster, still
  // reads the short way.
  'vrchat.avatar.change': (p) => {
    const avatar = avatarWorn(p.entry.data)

    return avatar ? (
      <>
        {p.subject} switched to the avatar<Quoted value={avatar} />.
      </>
    ) : (
      <>{p.subject} changed avatar.</>
    )
  },

  // ── Discord ─────────────────────────────────────────────────────────────────────────────────
  'discord.member.join': (p) => <>{p.subject} joined the Discord server.</>,
  'discord.member.leave': (p) => <>{p.subject} left the Discord server.</>,
  'discord.voice.join': (p) => <>{p.subject} joined {voice(p.text('channelName'))}.</>,
  'discord.voice.leave': (p) => <>{p.subject} left {voice(p.text('channelName'))}.</>,

  'discord.voice.move': (p) => {
    const to = p.text('channelName')
    const from = p.text('fromName')

    return from && to ? (
      <>
        {p.subject} moved from {from} to {to} in Discord voice.
      </>
    ) : (
      <>{p.subject} moved to {voice(to)}.</>
    )
  },

  'discord.members.snapshot': (p) => {
    const count = p.entry.data?.['count']
    return (
      <>
        Modbot read the Discord server's member list for the first time
        {typeof count === 'number' ? `: ${count.toLocaleString()} members` : ''}.
      </>
    )
  },

  'discord.member.ban': (p) => (
    <>
      {p.hasActor ? <>{p.actor} banned {p.subject} from the Discord server</> : <>{p.subject} was banned from the Discord server</>}
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),
  'discord.member.unban': (p) => (
    <>{p.hasActor ? <>{p.actor} unbanned {p.subject} on Discord</> : <>{p.subject} was unbanned on Discord</>}.</>
  ),
  'discord.member.kick': (p) => (
    <>
      {p.actor} kicked {p.subject} from the Discord server
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),
  'discord.member.timeout': (p) => (
    <>
      {p.hasActor ? <>{p.actor} timed out {p.subject} on Discord</> : <>{p.subject} was timed out on Discord</>}
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),
  'discord.member.timeout.remove': (p) => (
    <>{p.hasActor ? <>{p.actor} took {p.subject}'s Discord timeout off</> : <>{p.subject}'s Discord timeout was taken off</>}.</>
  ),
  'discord.member.nickname': (p) => (
    <>
      {p.subject} changed their Discord nickname
      {p.text('new') ? <> to {p.text('new')}</> : null}.
    </>
  ),
  'discord.message.remove': (p) => (
    <>
      {p.actor} removed {howMany(p, 'some')} of {p.subject}'s Discord messages.
    </>
  ),
  'discord.message.bulk-remove': (p) => (
    <>
      {p.actor} removed {howMany(p, 'many')} Discord messages at once.
    </>
  ),
  'discord.channel.create': (p) => <>{p.actor} created {named(p.text('name'), 'Discord channel')}.</>,
  'discord.channel.update': (p) => (
    <>
      {p.actor} changed {named(p.text('name'), 'Discord channel')}
      <Changed changed={p.changed} />.
      <ChangedLists changed={p.changed} />
    </>
  ),
  'discord.channel.delete': (p) => <>{p.actor} deleted {named(p.text('name'), 'Discord channel')}.</>,
  'discord.role.create': (p) => <>{p.actor} created {named(p.text('name'), 'Discord role')}.</>,
  'discord.role.update': (p) => {
    const given = permissions(p.entry.data?.['permissionsGiven'])
    const taken = permissions(p.entry.data?.['permissionsTaken'])
    return (
      <>
        {p.actor} changed {named(p.text('name'), 'Discord role')}
        <Changed changed={p.changed} />.
        <ChangedLists changed={p.changed} />
        <Bullets heading="Gave it" items={given} />
        <Bullets heading="Took away" items={taken} />
      </>
    )
  },
  'discord.role.delete': (p) => <>{p.actor} deleted {named(p.text('name'), 'Discord role')}.</>,

  'discord.role.assign': (p) => <>{p.subject} was given {named(p.text('roleName'), 'Discord role')}.</>,
  'discord.role.unassign': (p) => <>{p.subject} lost {named(p.text('roleName'), 'Discord role')}.</>,

  'modbot.discord.command': (p) => (
    <>
      {p.subject} used the Discord command {p.text('command') ? `/${p.text('command')}` : 'a command'}.
    </>
  ),

  'modbot.member.delete-asked': (p) => <>{p.subject} asked the staff to delete their data.</>,

  'modbot.discord.posted': (p) => {
    const count = p.entry.data?.['count']
    return (
      <>
        Modbot posted {typeof count === 'number' ? count.toLocaleString() : 'some'} moderation events to
        the Discord log channel.
      </>
    )
  },

  // ── Modbot accounts ─────────────────────────────────────────────────────────────────────────
  'modbot.chat.lookup': (p) => {
    const people = p.entry.data?.['people']
    const others = Array.isArray(people) ? people.length - 1 : 0

    // Through the MCP server, the person's own AI app ran the tool; the payload names it. A brief
    // read the popup's Activity entries for one instance or person (AI chat design §14).
    const via =
      p.text('via') === 'mcp'
        ? `through ${p.text('client') ?? 'an AI app'}`
        : p.text('via') === 'brief'
          ? 'for an AI brief'
          : 'in chat'

    return (
      <>
        {p.actor} asked about {p.subject}
        {others > 0 ? <> and {others === 1 ? '1 other person' : `${others} other people`}</> : null} {via}.
      </>
    )
  },

  'modbot.mcp.connect': (p) => <>{p.actor} connected {p.text('client') ?? 'an AI app'} to Modbot.</>,
  'modbot.mcp.disconnect': (p) => <>{p.actor} disconnected {p.text('client') ?? 'an AI app'} from Modbot.</>,

  'modbot.user.login': (p) => <>{p.subject} signed in to Modbot.</>,

  'modbot.user.login.failed': (p) => (
    <>
      A sign-in as {p.text('username') ?? 'an unknown account'} failed
      {p.text('address') ? <> from {p.text('address')}</> : null}.
    </>
  ),

  'modbot.user.password.change': (p) => <>{p.subject} changed their Modbot password.</>,

  'modbot.user.username.change': (p) => (
    <>
      {p.subject} changed their Modbot username
      {p.text('from') ? <> from {p.text('from')} to {p.text('to')}</> : null}.
    </>
  ),

  'modbot.user.contact.change': (p) => <>{p.subject}'s contact details changed.</>,
  'modbot.user.vrchat.link': (p) => <>{p.subject} proved which VRChat account is theirs.</>,
  'modbot.user.discord.link': (p) => <>{p.subject} proved which Discord account is theirs.</>,
  'modbot.user.discord.unlink': (p) => <>{p.subject}'s Discord account was disconnected.</>,
  'modbot.user.create': (p) => <>{p.actor} created the Modbot account {p.subject}.</>,

  'modbot.user.invite.create': (p) => (
    <>
      {p.actor} made an invite link
      {p.text('roles') ? <> for {p.text('roles')}</> : null}.
    </>
  ),

  'modbot.user.invite.use': () => <>An invite link was used to create a Modbot account.</>,
  'modbot.user.invite.revoke': (p) => <>{p.actor} took back an invite link.</>,
  'modbot.user.disable': (p) => <>{p.actor} disabled the Modbot account {p.subject}.</>,
  'modbot.user.enable': (p) => <>{p.actor} enabled the Modbot account {p.subject}.</>,

  'modbot.user.trial.start': (p) => (
    <>
      {p.actor} started {p.subject}'s trial
      {p.text('buddy') ? <> with {p.text('buddy')} as their buddy</> : null}.
    </>
  ),
  'modbot.user.trial.buddy': (p) => (
    <>
      {p.actor} made {p.text('buddy') ?? 'someone'} {p.subject}'s trial buddy.
    </>
  ),
  'modbot.user.trial.signoff': (p) => (
    <>
      {p.actor} {p.text('action') === 'taken-back' ? 'took back the sign-off of' : 'signed off'} “{p.text('item')}” on{' '}
      {p.subject}'s trial.
    </>
  ),
  'modbot.user.trial.remove': (p) => <>{p.actor} took the trial off {p.subject}.</>,
  'modbot.user.trial.close': (p) => <>{p.actor} closed {p.subject}'s trial.</>,

  'modbot.user.roles.change': (p) =>
    p.text('why') === 'discord-role' ? (
      <>
        Modbot changed {p.subject}'s roles to match Discord, from {p.text('before') || 'none'} to{' '}
        {p.text('after') || 'none'}.
      </>
    ) : (
      <>
        {p.actor} changed {p.subject}'s roles
        {p.text('before') !== null ? <>, from {p.text('before') || 'none'} to {p.text('after') || 'none'}</> : null}.
      </>
    ),

  'modbot.user.password.reset.create': (p) => <>{p.actor} made a password reset link for {p.subject}.</>,
  'modbot.user.password.reset.use': (p) => <>{p.subject} used a password reset link.</>,
  'modbot.user.sign-out-everywhere': (p) => <>{p.subject} was signed out of Modbot everywhere.</>,

  'modbot.role.create': (p) => <>{p.actor} created {named(p.text('name'), 'Modbot role')}.</>,
  'modbot.role.change': (p) =>
    p.text('moved') ? (
      <>
        {p.actor} moved {named(p.text('name'), 'Modbot role')} {p.text('moved')} past{' '}
        {named(p.text('past'), 'Modbot role')}.
      </>
    ) : (
      <>
        {p.actor} changed {named(p.text('name'), 'Modbot role')}
        <Changed changed={p.changed} />.
        <ChangedLists changed={p.changed} />
      </>
    ),
  'modbot.role.delete': (p) => <>{p.actor} deleted {named(p.text('name'), 'Modbot role')}.</>,
  'modbot.role.discord.map': (p) => (
    <>
      {p.actor} let {named(p.text('discordRoleName'), 'Discord role')} give {named(p.text('name'), 'Modbot role')}
      {p.text('direction') === 'both' ? ', both ways' : ''}.
    </>
  ),
  'modbot.role.discord.unmap': (p) => (
    <>
      {p.actor} stopped {named(p.text('discordRoleName'), 'Discord role')} giving {named(p.text('name'), 'Modbot role')}.
    </>
  ),
  'modbot.role.discord.apply': (p) => (
    <>
      {p.actor} applied Modbot roles from Discord
      {typeof p.entry.data?.taken === 'number' ? <>, taking away {p.entry.data.taken}</> : null}
      {typeof p.entry.data?.given === 'number' ? <> and giving {p.entry.data.given}</> : null}.
    </>
  ),
  'modbot.discord.snapshot.restore': (p) => (
    <>
      {p.actor} put the permissions of {p.text('kind') === 'channel' ? 'the channel' : 'the role'}{' '}
      {named(p.text('name'), p.text('kind') === 'channel' ? 'channel' : 'role')} back from a server snapshot.
    </>
  ),
  'modbot.role.discord.no-member-updates': () => (
    <>Modbot stopped giving Modbot roles from Discord roles: it isn't receiving member updates from Discord.</>
  ),
  'modbot.role.discord.held': (p) => (
    <>
      Modbot stopped giving Modbot roles from Discord roles: it would have taken roles from{' '}
      {typeof p.entry.data?.accounts === 'number' ? p.entry.data.accounts : 'several'} accounts at once.
    </>
  ),

  'modbot.apikey.create': (p) => <>{p.actor} created an API key.</>,
  'modbot.apikey.revoke': (p) => <>{p.actor} revoked an API key.</>,

  'modbot.outside-access.accept': (p) => <>{p.actor} opened Modbot to the internet.</>,
  'modbot.outside-access.withdraw': (p) => <>{p.actor} took back outside access.</>,

  'modbot.settings.change': (p) =>
    p.entry.data?.automatic === true && p.text('setting') === 'vrchatPictureUploads' ? (
      <>Modbot turned off Upload VRChat pictures.</>
    ) : (
    <>
      {p.actor} changed {p.text('setting') ? `the ${fieldName(p.text('setting')!)} setting` : "Modbot's settings"}
      {p.text('before') !== null || p.text('after') !== null ? (
        <>, from {p.text('before') || 'nothing'} to {p.text('after') || 'nothing'}</>
      ) : null}
      <Changed changed={p.changed} />.
      <ChangedLists changed={p.changed} />
    </>
    ),

  // ── Reviews of a moderator's pattern ────────────────────────────────────────────────────────
  'modbot.review.opened': (p) => (
    <>
      Modbot opened a review of {p.subject}
      {p.entry.description ? <>: {p.entry.description}</> : null}
    </>
  ),

  'modbot.review.closed': (p) => (
    <>
      {p.actor} closed a review of {p.subject}
      {p.text('note') ? <>: {p.text('note')}</> : null}.
    </>
  ),

  // ── Member reports ──────────────────────────────────────────────────────────────────────────
  //
  // Said without the reporter, who is on the Reports page and nowhere else, and without the words
  // that were written or the close note.
  'modbot.report.open': (p) => <>A member reported {p.subject}.</>,

  'modbot.report.close': (p) => <>{p.actor} closed a member report about {p.subject}.</>,

  // ── Case files ──────────────────────────────────────────────────────────────────────────────
  'modbot.report.created': (p) => (
    <>
      {p.actor} wrote a case file for {p.subject}
      {reasons(p) ? <>: {reasons(p)}</> : null}.
    </>
  ),

  'modbot.report.updated': (p) => <>{p.actor} edited the case file for {p.subject}.</>,

  'modbot.report.withdrawn': (p) => (
    <>
      {p.actor} withdrew the case file for {p.subject}
      {p.text('note') ? <>: {p.text('note')}</> : null}.
    </>
  ),

  'modbot.report.snapshot.recaptured': (p) => (
    <>The profile kept on {p.subject}'s case file was taken again from a fresher one.</>
  ),

  'modbot.ban-reasons.change': (p) => <>{p.actor} changed the list of ban reasons.</>,

  // ── Moderation done from Modbot ─────────────────────────────────────────────────────────────
  //
  // Worded so these read differently from VRChat's own entries for the same moment. VRChat's say
  // Modbot's account did it; these say who decided to.
  'modbot.action.kick': (p) => (
    <>
      {p.actor} kicked {p.subject} from the group
      {reasons(p) ? <>: {reasons(p)}</> : null}.
    </>
  ),

  'modbot.action.ban': (p) => (
    <>
      {p.actor} banned {p.subject} from the group
      {reasons(p) ? <>: {reasons(p)}</> : null}.
    </>
  ),

  'modbot.action.unban': (p) => (
    <>
      {p.actor} unbanned {p.subject}
      {reasons(p) ? <>: {reasons(p)}</> : null}.
    </>
  ),

  'modbot.action.discord.ban': (p) => (
    <>
      {p.actor} banned {p.subject} from the Discord server
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),

  'modbot.action.discord.unban': (p) => (
    <>
      {p.actor} lifted {p.subject}'s Discord ban
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),

  'modbot.action.discord.kick': (p) => (
    <>
      {p.actor} removed {p.subject} from the Discord server
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),

  'modbot.action.discord.timeout': (p) => (
    <>
      {p.actor} timed {p.subject} out on Discord
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),

  'modbot.action.failed': (p) => (
    <>
      {p.actor} tried to {p.text('action') ?? 'act on'} {p.subject} and VRChat refused
      {p.text('vrchatSaid') ? <>: {p.text('vrchatSaid')}</> : null}.
    </>
  ),

  // ── Notes ───────────────────────────────────────────────────────────────────────────────────
  //
  // The note itself is in the sentence, because a row that said only "wrote a note" would make a
  // reader open something to learn what the whole entry is. `text` is what Modbot writes; an
  // imported note carries whatever its file held, so `description` stands in for it.
  'modbot.note.add': (p) => (
    <>
      {/* Only a brief saved here carries both keys; an imported payload's `writtenBy` marks nothing. */}
      {p.actor}{' '}
      {p.text('writtenBy') === 'ai' && p.text('aiCallId') && !p.text('importId') ? 'saved an AI brief as a note' : 'wrote a note'}{' '}
      about {p.subject}
      {p.text('text') ?? p.text('description') ? <>: {p.text('text') ?? p.text('description')}</> : null}.
    </>
  ),

  'modbot.note.take-back': (p) => (
    <>
      {p.actor} took back a note about {p.subject}
      {p.text('text') ? <>: {p.text('text')}</> : null}.
    </>
  ),

  // ── Watches ─────────────────────────────────────────────────────────────────────────────────
  //
  // The reason is in each sentence, for the reason a note's text is: it is the whole entry.
  'modbot.watch.add': (p) => (
    <>
      {p.actor} started watching {p.subject}
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),

  'modbot.watch.end': (p) =>
    p.text('ended') === 'expired' ? (
      <>
        The watch on {p.subject} ran out{p.text('reason') ? <>: {p.text('reason')}</> : null}.
      </>
    ) : (
      <>
        {p.actor} stopped watching {p.subject}
        {p.text('reason') ? <>: {p.text('reason')}</> : null}.
      </>
    ),

  'modbot.watch.followed-up': (p) => (
    <>
      {p.actor} followed up on {p.subject}
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),

  // ── Appeals ─────────────────────────────────────────────────────────────────────────────────
  //
  // The note is in the first sentence, for the reason a watch's reason is: it is the whole entry.
  'modbot.appeal.add': (p) => (
    <>
      {p.actor} logged an appeal from {p.subject}
      {p.text('description') && p.text('description') !== 'Appeal received' ? <>: {p.text('description')}</> : null}.
    </>
  ),

  'modbot.appeal.decide': (p) => (
    <>
      {p.actor} {p.text('outcome') === 'upheld' ? 'upheld' : 'turned down'} the appeal from {p.subject}.
    </>
  ),

  // ── Evidence ────────────────────────────────────────────────────────────────────────────────
  //
  // Each of these is about a case file, and the "Case file" link after the sentence opens it. The
  // file is named as it was put on, which is what the person doing it saw.
  'modbot.evidence.attach': (p) => (
    <>
      {p.actor} attached {p.text('fileName') ?? 'a file'} to a case file.
    </>
  ),

  'modbot.evidence.detach': (p) => (
    <>
      {p.actor} took {p.text('fileName') ?? 'a file'} off a case file.
    </>
  ),

  'modbot.evidence.view': (p) => (
    <>
      {p.actor} viewed {p.text('fileName') ?? 'a file'}.
    </>
  ),

  'modbot.evidence.download': (p) => (
    <>
      {p.actor} downloaded {p.text('fileName') ?? 'a file'}.
    </>
  ),

  'modbot.evidence.destroy': (p) => (
    <>
      {p.actor} destroyed {p.text('fileName') ?? 'a file'}
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),

  // ── Modbot's own workings ───────────────────────────────────────────────────────────────────
  'modbot.sync.failed': (p) => (
    <>
      A sync failed{p.text('sync') ? <> ({p.text('sync')})</> : null}
      {p.text('error') ? <>: {p.text('error')}</> : null}.
    </>
  ),

  'modbot.ratelimit.coldstop': (p) => (
    <>
      VRChat rate limited Modbot, so {p.text('bucket') ? `the ${p.text('bucket')} lane` : 'a lane'} stopped
      until it clears.
    </>
  ),

  'modbot.waf.blocked': () => <>Cloudflare blocked one of Modbot's requests to VRChat.</>,

  'modbot.migration.applied': (p) => (
    <>
      A database change was applied{p.text('name') ? <>: {p.text('name')}</> : null}.
    </>
  ),

  'modbot.retention.pruned': (p) => (
    <>
      Old facts were deleted under the retention settings
      {p.text('dropped') ? <>: {p.text('dropped')}</> : null}.
    </>
  ),

  'modbot.ai.limit.reached': (p) => <>{p.text('message') ?? 'An AI spend limit was reached.'}</>,

  'modbot.partition.created': (p) => (
    <>
      A new month of the fact log was created{p.text('name') ? <>: {p.text('name')}</> : null}.
    </>
  ),

  'modbot.user.purged': (p) => {
    const facts = p.entry.data?.['facts']
    return (
      <>
        Every fact about one person was erased on request
        {typeof facts === 'number' ? <>, {facts.toLocaleString()} of them</> : null}.
      </>
    )
  },

  // ── Join requests answered from Modbot ─────────────────────────────────────────────────────
  'modbot.action.request.approve': (p) => (
    <>
      {p.actor} let {p.subject} into the group
      {(reasons(p) ?? p.text('note')) ? <>: {reasons(p) ?? p.text('note')}</> : null}.
    </>
  ),

  'modbot.action.request.reject': (p) => (
    <>
      {p.actor} turned down {p.subject}'s request to join the group
      {(reasons(p) ?? p.text('note')) ? <>: {reasons(p) ?? p.text('note')}</> : null}.
    </>
  ),

  // ── Calendar ────────────────────────────────────────────────────────────────────────────────
  //
  // The event is named by its title in quotes: its id means nothing to a moderator, and the title
  // is kept in every one of these payloads.
  'modbot.calendar.event.create': (p) => {
    const starts = when(p.text('startsAt'))

    // Made on VRChat and read in by Modbot (calendar design §12): nobody in Modbot planned it.
    if (p.text('on') === 'vrchat')
      return (
        <>
          Modbot added the event<QuotedEvent value={p.text('title')} /> from VRChat's calendar
          {starts ? <>, for {starts}</> : null}
          {repeats(p.entry.data)}.
        </>
      )

    return (
      <>
        {p.actor} planned the event<QuotedEvent value={p.text('title')} />
        {starts ? <> for {starts}</> : null}
        {repeats(p.entry.data)}
        {p.text('state') === 'draft' ? ' as a draft' : null}.
      </>
    )
  },

  'modbot.calendar.event.change': (p) => {
    const before = record(p.entry.data?.['before'])
    const after = record(p.entry.data?.['after'])
    const published = before?.['state'] === 'draft' && after?.['state'] !== 'draft'
    const fields = differences(before, after, CALENDAR_FIELDS)

    // Before 2026-09-25 the description, pictures, languages, platforms, tags, category, visibility
    // and notifying were not kept, so an edit to only those left no difference to show.
    const unrecorded = fields.length === 0 && !published && before !== null && !('description' in before)

    // Only the time changed -- a drag on the calendar, most often: said as the move it was.
    const retimed = before && after ? timeChange(before, after) : null

    if (p.text('on') === 'vrchat')
      return (
        <>
          The event<QuotedEvent value={p.text('title')} /> was changed on VRChat
          {fields.length > 0 ? <>: {fields.join('; ')}</> : null}.
        </>
      )

    if (p.text('on') === 'google')
      return (
        <>
          The event<QuotedEvent value={p.text('title')} /> was changed on Google Calendar
          {fields.length > 0 ? <>: {fields.join('; ')}</> : null}.
        </>
      )

    if (retimed && fields.length === 1 && !published) {
      return retimed.moved ? (
        <>
          {p.actor} moved the event<QuotedEvent value={p.text('title')} /> from {retimed.from} to {retimed.to}.
        </>
      ) : (
        <>
          {p.actor} changed when the event<QuotedEvent value={p.text('title')} /> ends, from {retimed.from} to {retimed.to}.
        </>
      )
    }

    return (
      <>
        {p.actor} {published ? 'published the draft event' : 'changed the event'}
        <QuotedEvent value={p.text('title')} />
        {fields.length > 0 ? <>: {fields.join('; ')}</> : null}
        {unrecorded ? ', in a part Modbot did not record then' : null}.
      </>
    )
  },

  'modbot.calendar.event.cancel': (p) => (
    <>
      {p.actor} cancelled the event<QuotedEvent value={p.text('title')} />.
    </>
  ),

  // One date of a repeating event, cancelled or changed on its own (calendar design §2.2).
  'modbot.calendar.date.cancel': (p) => {
    const starts = when(p.text('startsAt') ?? p.text('date'))
    return (
      <>
        {p.actor} cancelled the event<QuotedEvent value={p.text('title')} />
        {starts ? <> on {starts}</> : ' on one date'}, leaving its other dates.
      </>
    )
  },

  'modbot.calendar.date.change': (p) => {
    const before = record(p.entry.data?.['before'])
    const after = record(p.entry.data?.['after'])
    const retimed = before && after ? timeChange(before, after) : null
    const renamed = before && after && before['title'] !== after['title'] ? after['title'] : null
    const starts = when(p.text('date'))

    return (
      <>
        {p.actor} changed one date of the event<QuotedEvent value={p.text('title')} />
        {retimed ? (retimed.moved ? <>, moving it from {retimed.from} to {retimed.to}</> : <>, its end from {retimed.from} to {retimed.to}</>) : starts ? <>, {starts}</> : null}
        {typeof renamed === 'string' ? <>, calling it<Quoted value={renamed} /></> : null}.
      </>
    )
  },

  'modbot.calendar.event.delete': (p) =>
    p.text('on') === 'vrchat' ? (
      <>
        The event<QuotedEvent value={p.text('title')} /> was deleted on VRChat.
      </>
    ) : (
      <>
        {p.actor} deleted the event<QuotedEvent value={p.text('title')} />.
      </>
    ),

  'modbot.calendar.event.open': (p) => {
    const starts = when(p.text('occurrenceStartsAt'))
    return (
      <>
        The event<QuotedEvent value={p.text('title')} /> started{starts ? <> ({starts})</> : null}.
      </>
    )
  },

  'modbot.calendar.event.finish': (p) => (
    <>
      The event<QuotedEvent value={p.text('title')} /> is over.
    </>
  ),

  // `byHand`: somebody pressed Open now, and is the actor.
  'modbot.calendar.instance.open': (p) =>
    p.entry.data?.['byHand'] === true ? (
      <>
        {p.actor} opened {p.place ?? 'an instance'} for the event<QuotedEvent value={p.text('title')} />.
      </>
    ) : (
      <>
        Modbot opened {p.place ?? 'an instance'} for the event<QuotedEvent value={p.text('title')} />.
      </>
    ),

  'modbot.calendar.instance.fail': (p) => (
    <>
      Modbot could not open an instance{p.world ? <> of {p.world}</> : null} for the event
      <QuotedEvent value={p.text('title')} />
      {p.text('error') ? <>: {p.text('error')}</> : null}.
    </>
  ),

  'modbot.calendar.invite.send': (p) =>
    p.text('via') === 'discord' ? (
      <>
        Modbot sent {p.subject} a Discord message inviting them to the event<QuotedEvent value={p.text('title')} />.
      </>
    ) : (
      <>
        Modbot invited {p.subject} to the event<QuotedEvent value={p.text('title')} /> in VRChat.
      </>
    ),

  // `via`: me (the member pressed the /me button) or account (a staff account's own switch).
  'modbot.calendar.invites.on': (p) =>
    p.text('via') === 'account' ? (
      <>{p.actor} turned on event invites for their account.</>
    ) : (
      <>{p.subject} asked for event invites with /me.</>
    ),

  'modbot.calendar.invites.off': (p) =>
    p.text('via') === 'account' ? (
      <>{p.actor} turned off event invites for their account.</>
    ) : (
      <>{p.subject} stopped event invites with /me.</>
    ),

  'modbot.calendar.invite.fail': (p) => (
    <>
      Modbot could not invite {p.subject} to the event<QuotedEvent value={p.text('title')} />
      {p.text('problem') ? <>: {p.text('problem')}</> : null}.
    </>
  ),

  // `check`: a create that got no answer was not tried again, because Modbot could not read
  // VRChat's calendar to see whether the first try had made the event after all.
  'modbot.calendar.publish.fail': (p) =>
    p.text('action') === 'check' ? (
      <>
        Modbot held off adding<QuotedEvent value={p.text('title')} /> to VRChat's calendar again, because it could not
        check whether the first try went through{p.text('error') ? <>: {p.text('error')}</> : null}.
      </>
    ) : (
      <>
        {publishFailure(p.text('place'), p.text('action'), <QuotedEvent value={p.text('title')} />)}
        {p.text('error') ? <>: {p.text('error')}</> : null}.
      </>
    ),

  'modbot.calendar.publish.done': (p) => <>{published(p.text('place'), <QuotedEvent value={p.text('title')} />)}.</>,

  // `was`: the place's state before. Only one that was published had anything to take down.
  'modbot.calendar.publish.remove': (p) =>
    p.text('was') === 'published' ? (
      <>{takenDown(p.text('place'), <QuotedEvent value={p.text('title')} />)}.</>
    ) : (
      <>
        Modbot stopped publishing<QuotedEvent value={p.text('title')} /> {placeName(p.text('place'))}.
      </>
    ),

  // `title` is there only when the event was already saved; a new event's create names the same file id.
  'modbot.calendar.picture.upload': (p) =>
    p.text('title') ? (
      <>
        {p.actor} uploaded a picture to VRChat for<QuotedEvent value={p.text('title')} />.
      </>
    ) : (
      <>{p.actor} uploaded a picture to VRChat for a new event.</>
    ),

  'modbot.calendar.feed.regenerate': (p) =>
    p.entry.data?.['replaced'] === true ? (
      <>{p.actor} made a new calendar feed link, and the old one stopped working.</>
    ) : (
      <>{p.actor} made the calendar feed link.</>
    ),

  // An event alert finished (event alerts design §8). Counts only; it names no member.
  'modbot.calendar.alert.send': (p) => {
    const count = (key: string) => {
      const n = p.entry.data?.[key]
      return typeof n === 'number' ? n : 0
    }
    const date = when(p.text('occurrenceStartsAt'))
    const parts = [
      count('direct') > 0 ? `${count('direct')} by direct message` : null,
      count('ping') > 0 ? `${count('ping')} by ping` : null,
      count('closed') > 0 ? `${count('closed')} with direct messages closed` : null,
      count('failed') > 0 ? `${count('failed')} failed` : null,
      count('skipped') > 0 ? `${count('skipped')} skipped` : null,
    ].filter((part): part is string => part !== null)
    return (
      <>
        Modbot alerted members about<QuotedEvent value={p.text('title')} />
        {date ? <> on {date}</> : null}
        {parts.length > 0 ? <>: {parts.join(', ')}</> : null}.
      </>
    )
  },

  // A world picked from a world list (world lists design §7): for a date, by Modbot unless somebody
  // asked to pick again, or as the next game during the event.
  'modbot.calendar.world.pick': (p) => {
    const world = <Quoted value={p.text('worldName') ?? p.text('worldId')} />
    const list = <Quoted value={p.text('list')} />
    const instead = p.text('putBack') ? <>, in place of<Quoted value={p.text('putBackName') ?? p.text('putBack')} /></> : null
    const people = p.entry.data?.['people']
    const date = when(p.text('occurrenceStartsAt'))

    if (p.text('kind') === 'game')
      return (
        <>
          {p.actor} picked{world} from{list} as the next game at<QuotedEvent value={p.text('title')} />
          {typeof people === 'number' ? <>, for {people} {people === 1 ? 'person' : 'people'}</> : null}
          {instead}.
        </>
      )

    return (
      <>
        {p.hasActor ? p.actor : 'Modbot'} picked{world} from{list} for the event<QuotedEvent value={p.text('title')} />
        {date ? <> on {date}</> : null}
        {instead}.
      </>
    )
  },

  // ── World lists ─────────────────────────────────────────────────────────────────────────────
  'modbot.world-list.create': (p) => (
    <>
      {p.actor} made the world list<Quoted value={p.text('name')} />.
    </>
  ),

  'modbot.world-list.change': (p) => {
    const before = record(p.entry.data?.['before'])
    const renamedFrom = typeof before?.['name'] === 'string' && before['name'] !== p.text('name') ? before['name'] : null
    const added = p.entry.data?.['added']
    const removed = p.entry.data?.['removed']
    const counts = [
      typeof added === 'number' && added > 0 ? `${added} ${added === 1 ? 'world' : 'worlds'} added` : null,
      typeof removed === 'number' && removed > 0 ? `${removed} taken out` : null,
    ].filter((c) => c !== null)

    return (
      <>
        {p.actor} changed the world list<Quoted value={p.text('name')} />
        {renamedFrom ? <> (was “{renamedFrom}”)</> : null}
        {counts.length > 0 ? <>: {counts.join(', ')}</> : null}.
      </>
    )
  },

  'modbot.world-list.delete': (p) => (
    <>
      {p.actor} deleted the world list<Quoted value={p.text('name')} />.
    </>
  ),

  // ── Event categories ────────────────────────────────────────────────────────────────────────
  'modbot.calendar-category.create': (p) => (
    <>
      {p.actor} made the event category<Quoted value={p.text('name')} />.
    </>
  ),

  'modbot.calendar-category.change': (p) => {
    const before = p.text('before')

    return (
      <>
        {p.actor} renamed the event category<Quoted value={before} /> to<Quoted value={p.text('name')} />.
      </>
    )
  },

  'modbot.calendar-category.delete': (p) => {
    const events = p.entry.data?.['events']

    return (
      <>
        {p.actor} deleted the event category<Quoted value={p.text('name')} />
        {typeof events === 'number' && events > 0 ? <>, which {events} {events === 1 ? 'event' : 'events'} carried</> : null}.
      </>
    )
  },

  // ── Event templates ─────────────────────────────────────────────────────────────────────────
  'modbot.calendar-template.create': (p) => (
    <>
      {p.actor} made the event template<Quoted value={p.text('name')} />.
    </>
  ),

  'modbot.calendar-template.change': (p) => {
    const before = p.text('before')
    const name = p.text('name')

    return (
      <>
        {p.actor} changed the event template<Quoted value={before && before !== name ? before : name} />
        {before && before !== name ? <> and renamed it to<Quoted value={name} /></> : null}.
      </>
    )
  },

  'modbot.calendar-template.delete': (p) => (
    <>
      {p.actor} deleted the event template<Quoted value={p.text('name')} />.
    </>
  ),

  // ── Giveaways ───────────────────────────────────────────────────────────────────────────────
  'modbot.giveaway.create': (p) => (
    <>
      {p.actor} set up the giveaway<Quoted value={p.text('name')} />
      {p.text('prize') ? <> for {p.text('prize')}</> : null}
      {p.text('state') === 'draft' ? ' as a draft' : null}.
    </>
  ),

  'modbot.giveaway.change': (p) => {
    const before = record(p.entry.data?.['before'])
    const after = record(p.entry.data?.['after'])
    const published = before?.['state'] === 'draft' && after?.['state'] !== 'draft'
    const fields = differences(before, after, GIVEAWAY_FIELDS)

    return (
      <>
        {p.actor} {published ? 'published the draft giveaway' : 'changed the giveaway'}
        <Quoted value={p.text('name')} />
        {fields.length > 0 ? <>: {fields.join('; ')}</> : null}.
      </>
    )
  },

  'modbot.giveaway.open': (p) => (
    <>
      {p.actor} opened entries for the giveaway<Quoted value={p.text('name')} />.
    </>
  ),

  'modbot.giveaway.close': (p) =>
    p.hasActor ? (
      <>
        {p.actor} closed entries for the giveaway<Quoted value={p.text('name')} />.
      </>
    ) : (
      <>
        Entries for the giveaway<Quoted value={p.text('name')} /> closed.
      </>
    ),

  'modbot.giveaway.enter': (p) =>
    p.entry.data?.['qualified'] === false ? (
      <>
        {p.subject} tried to enter the giveaway<Quoted value={p.text('name')} /> but could not
        {p.text('because') ? <>: {p.text('because')}</> : null}.
      </>
    ) : (
      <>
        {p.subject} entered the giveaway<Quoted value={p.text('name')} />.
      </>
    ),

  'modbot.giveaway.withdraw': (p) => (
    <>
      {p.subject} left the giveaway<Quoted value={p.text('name')} />.
    </>
  ),

  'modbot.giveaway.draw': (p) => {
    const draw = p.entry.data?.['drawNumber']
    const verb = typeof draw === 'number' && draw > 1 ? 'drew again for' : 'drew'
    const inDraw = p.entry.data?.['inDraw']
    const names = winnerNames(p.entry.data?.['winners'])

    return (
      <>
        {p.hasActor ? p.actor : 'Modbot'} {verb} the giveaway
        <Quoted value={p.text('name')} />
        {names ? <>: {names} won</> : null}
        {typeof inDraw === 'number' ? <>, out of {inDraw.toLocaleString()} in the draw</> : null}.
      </>
    )
  },

  'modbot.giveaway.cancel': (p) => (
    <>
      {p.actor} cancelled the giveaway<Quoted value={p.text('name')} />.
    </>
  ),

  'modbot.giveaway.delete': (p) => (
    <>
      {p.actor} deleted the giveaway<Quoted value={p.text('name')} />.
    </>
  ),

  'modbot.giveaway.winner.announce': (p) => (
    <>
      Modbot named {p.entry.data?.['winners'] === 1 ? 'the winner' : 'the winners'} of the giveaway
      <Quoted value={p.text('name')} /> in the Discord channel.
    </>
  ),

  // Written both when the Discord post fails and when a timed draw cannot be made; the payload
  // does not say which, so the sentence does not either.
  'modbot.giveaway.publish.fail': (p) => (
    <>
      The giveaway<Quoted value={p.text('name')} /> ran into a problem
      {p.text('error') ? <>: {p.text('error')}</> : null}.
    </>
  ),

  // ── Posts (posts design §5) ─────────────────────────────────────────────────────────────────
  //
  // The post is named by its title in quotes when it has one; a post with none is "a post".
  'modbot.post.create': (p) => (
    <>
      {p.actor} {p.text('status') === 'draft' ? 'saved a draft post' : 'scheduled the post'}
      <Quoted value={p.text('title')} />.
    </>
  ),

  'modbot.post.change': (p) => (
    <>
      {p.actor}{' '}
      {p.entry.data?.['postNow'] === true
        ? 'sent the post now'
        : p.text('tryAgain')
          ? `tried the post again on ${siteName(p.text('tryAgain'))}`
          : 'changed the post'}
      <Quoted value={p.text('title')} />.
    </>
  ),

  'modbot.post.cancel': (p) => (
    <>
      {p.actor} {p.entry.data?.['deleted'] === true ? 'deleted the draft post' : 'cancelled the post'}
      <Quoted value={p.text('title')} />.
    </>
  ),

  'modbot.post.send': (p) => (
    <>
      Posted<Quoted value={p.text('title')} /> on {siteName(p.text('network'))}.
    </>
  ),

  'modbot.post.fail': (p) => (
    <>
      The post<Quoted value={p.text('title')} /> did not go to {siteName(p.text('network'))}
      {p.text('error') ? <> ({p.text('error')})</> : null}.
    </>
  ),

  'modbot.post.edit': (p) => (
    <>
      {p.actor} edited the post<Quoted value={p.text('title')} /> on {siteName(p.text('network'))}.
    </>
  ),

  'modbot.post.remove': (p) => (
    <>
      {p.actor} deleted the post<Quoted value={p.text('title')} /> on {siteName(p.text('network'))}.
    </>
  ),

  'modbot.post.pin': (p) => (
    <>
      The post<Quoted value={p.text('title')} /> was pinned on {siteName(p.text('network'))}.
    </>
  ),

  'modbot.post.unpin': (p) => (
    <>
      The post<Quoted value={p.text('title')} /> was unpinned on {siteName(p.text('network'))}.
    </>
  ),

  'modbot.post.picture.upload': (p) => <>{p.actor} uploaded a post picture to VRChat.</>,

  // ── Bluesky replies, mentions and quotes (posts design §4.2f) ─────────────────────────────
  'modbot.bluesky.reply': (p) => <BlueskyPost p={p} did="replied" answers={p.text('title')} />,
  'modbot.bluesky.mention': (p) => <BlueskyPost p={p} did="mentioned the group" />,
  'modbot.bluesky.quote': (p) => <BlueskyPost p={p} did="quoted a post of the group" />,

  // ── Twitch (Twitch design) ──────────────────────────────────────────────────────────────────
  'modbot.twitch.online': (p) => (
    <>
      The channel went live on Twitch<Quoted value={p.text('title')} />.
    </>
  ),

  'modbot.twitch.update': (p) => (
    <>
      The Twitch stream<Quoted value={p.text('title')} /> changed.
    </>
  ),

  'modbot.twitch.offline': (p) => (
    <>
      The channel went offline on Twitch<Quoted value={p.text('title')} />.
    </>
  ),

  'modbot.twitch.link': (p) => (
    <>
      {p.actor} {p.text('eventId') ? 'linked' : 'unlinked'} the Twitch stream<Quoted value={p.text('title')} />{' '}
      {p.text('eventId') ? 'to an event' : 'from its event'}.
    </>
  ),

  // ── Saved lists ─────────────────────────────────────────────────────────────────────────────
  'modbot.list.create': (p) => (
    <>
      {p.actor} made the list<Quoted value={p.text('name')} />.
    </>
  ),

  'modbot.list.change': (p) => {
    const before = record(p.entry.data?.['before'])
    const renamedFrom = typeof before?.['name'] === 'string' && before['name'] !== p.text('name') ? before['name'] : null

    return (
      <>
        {p.actor} changed the list<Quoted value={p.text('name')} />
        {renamedFrom ? <> (was “{renamedFrom}”)</> : null}.
      </>
    )
  },

  'modbot.list.delete': (p) => (
    <>
      {p.actor} deleted the list<Quoted value={p.text('name')} />.
    </>
  ),

  // ── Partners ────────────────────────────────────────────────────────────────────────────────
  'modbot.partner.create': (p) => (
    <>
      {p.actor} added the partner<Quoted value={p.text('name')} />.
    </>
  ),

  'modbot.partner.change': (p) => {
    const changed = p.entry.data?.['changed']
    const fields = Array.isArray(changed) ? changed.filter((c) => typeof c === 'string').join(', ') : ''

    return (
      <>
        {p.actor} changed the partner<Quoted value={p.text('name')} />
        {fields ? <> ({fields})</> : null}.
      </>
    )
  },

  'modbot.partner.delete': (p) => (
    <>
      {p.actor} deleted the partner<Quoted value={p.text('name')} />.
    </>
  ),

  // ── Feedback ────────────────────────────────────────────────────────────────────────────────
  'modbot.feedback.send': (p) => {
    const kind = p.text('kind')
    return (
      <>
        {p.actor} sent feedback{kind ? <> ({kind})</> : null} to the Modbot admins.
      </>
    )
  },

  'modbot.feedback.status': (p) => (
    <>
      {p.actor} marked a piece of feedback as {p.text('status') ?? 'a new status'}.
    </>
  ),

  // ── Terms and rules ─────────────────────────────────────────────────────────────────────────
  'modbot.term.change': (p) => (
    <>
      {p.actor} {doneTo(p.text('action'))} the term<Quoted value={p.text('name')} />.
    </>
  ),

  'modbot.rule.change': (p) => {
    const number = p.entry.data?.['number']

    return (
      <>
        {p.actor} {doneTo(p.text('action'))} the rule<Quoted value={p.text('title')} />
        {p.text('action') === 'moved' && typeof number === 'number' ? <> to number {number}</> : null}.
      </>
    )
  },

  // A Discord role a saved list gave or took (roles from lists design §7).
  'modbot.list.role.give': (p) => (
    <>
      Modbot gave {p.subject} {named(p.text('roleName'), 'Discord role')}, because they are in the list
      <Quoted value={p.text('listName')} />.
    </>
  ),

  'modbot.list.role.take': (p) => (
    <>
      Modbot took {named(p.text('roleName'), 'Discord role')} away from {p.subject}, because they are no longer in the
      list<Quoted value={p.text('listName')} />.
    </>
  ),

  // A Discord or VRChat group role a supporter's tier gave or took. A VRChat role has no name in the fact, only an id.
  'modbot.supporter.role.give': (p) => (
    <>
      Modbot gave {p.subject} {named(p.text('roleName'), `${p.text('platform') ?? 'Discord'} role`)} as a supporter.
    </>
  ),

  'modbot.supporter.role.take': (p) => (
    <>
      Modbot took {named(p.text('roleName'), `${p.text('platform') ?? 'Discord'} role`)} away from {p.subject} as a
      supporter.
    </>
  ),

  // A VRChat or Discord role an automatic role rule gave or took. The reason is the rule's own
  // short phrase ("Companion not running"). A VRChat role has no name in the fact, only an id.
  'modbot.automatic.role.give': (p) => (
    <>
      Modbot gave {p.subject} {named(p.text('roleName'), `${p.text('platform') ?? 'Discord'} role`)}
      {p.text('ruleName') ? <> ({p.text('ruleName')})</> : null}.
    </>
  ),

  'modbot.automatic.role.take': (p) => (
    <>
      Modbot took {named(p.text('roleName'), `${p.text('platform') ?? 'Discord'} role`)} from {p.subject}
      {p.text('ruleName') ? <> ({p.text('ruleName')})</> : null}
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),

  // A Discord role a member picked on a role menu.
  'modbot.rolemenu.role.give': (p) => (
    <>
      Modbot gave {p.subject} {named(p.text('roleName'), 'Discord role')} from the role menu
      <Quoted value={p.text('menuName')} />.
    </>
  ),

  'modbot.rolemenu.role.take': (p) => (
    <>
      Modbot took {named(p.text('roleName'), 'Discord role')} away from {p.subject} on the role menu
      <Quoted value={p.text('menuName')} />.
    </>
  ),

  'modbot.list.role.stop': (p) => {
    const taking = p.entry.data?.['taking']

    return (
      <>
        Modbot stopped giving {named(p.text('roleName'), 'Discord role')} from the list
        <Quoted value={p.text('listName')} />
        {typeof taking === 'number' ? <>: it would take it from {taking.toLocaleString()} people at once</> : null}.
      </>
    )
  },

  // The payload names the format and the count, never the people in the file.
  'modbot.list.export': (p) => {
    const count = p.entry.data?.['count']
    const format = p.text('format')

    return (
      <>
        {p.actor} exported the list<Quoted value={p.text('name')} />
        {typeof count === 'number' ? <>, {count.toLocaleString()} {count === 1 ? 'person' : 'people'}</> : null}
        {format ? <>, as {format.toUpperCase()}</> : null}.
      </>
    )
  },

  // ── Webhooks ────────────────────────────────────────────────────────────────────────────────
  'modbot.webhook.create': (p) => (
    <>
      {p.actor} created the webhook<Quoted value={p.text('name')} />
      {p.text('url') ? <> sending to {p.text('url')}</> : null}.
    </>
  ),

  'modbot.webhook.change': (p) => {
    const before = record(p.entry.data?.['before'])
    const after = record(p.entry.data?.['after'])
    const name = typeof after?.['name'] === 'string' ? after['name'] : null
    const fields = differences(before, after, WEBHOOK_FIELDS)

    if (fields.length === 0 && before?.['enabled'] !== after?.['enabled'])
      return (
        <>
          {p.actor} turned the webhook<Quoted value={name} /> {after?.['enabled'] ? 'on' : 'off'}.
        </>
      )

    return (
      <>
        {p.actor} changed the webhook<Quoted value={name} />
        {fields.length > 0 ? <>: {fields.join('; ')}</> : null}.
      </>
    )
  },

  'modbot.webhook.secret.change': (p) => (
    <>
      {p.actor} made a new secret for the webhook<Quoted value={p.text('name')} />.
    </>
  ),

  'modbot.webhook.delete': (p) => (
    <>
      {p.actor} deleted the webhook<Quoted value={p.text('name')} />.
    </>
  ),

  'modbot.webhook.disable': (p) => (
    <>
      Modbot turned off the webhook<Quoted value={p.text('name')} />
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),

  // ── AutoMod ─────────────────────────────────────────────────────────────────────────────────
  'modbot.ai-moderation.flag': (p) => (
    <>
      {rule(p.text('ruleKind'), p.text('ruleName'))} flagged {p.subject}'s {targetWord(p.text('target'))}
      {p.entry.data?.['trial'] === true ? ' while it was being tested' : null}
      {p.text('matched') ? (
        <>
          :<Quoted value={p.text('matched')} />
        </>
      ) : null}
      .
    </>
  ),

  'modbot.ai-moderation.flag.confirm': (p) => (
    <>
      {p.actor} agreed with {rule(p.text('ruleKind'), p.text('ruleName'), false)} flagging {p.subject}.
    </>
  ),

  'modbot.ai-moderation.flag.dismiss': (p) => (
    <>
      {p.actor} dismissed a flag on {p.subject} from {rule(p.text('ruleKind'), p.text('ruleName'), false)}.
    </>
  ),

  'modbot.ai-moderation.message-delete': (p) => (
    <AutoModAction
      p={p}
      did={<>deleted {p.subject}'s Discord message</>}
      tried={<>delete {p.subject}'s Discord message</>}
    />
  ),

  'modbot.ai-moderation.timeout': (p) => {
    const minutes = p.entry.data?.['minutes']
    const span = typeof minutes === 'number' ? <> for {duration(minutes * 60)}</> : null
    return (
      <AutoModAction
        p={p}
        did={
          <>
            timed out {p.subject} on Discord{span}
          </>
        }
        tried={
          <>
            time out {p.subject} on Discord{span}
          </>
        }
      />
    )
  },

  'modbot.ai-moderation.group-ban': (p) => (
    <AutoModAction p={p} did={<>banned {p.subject} from the group</>} tried={<>ban {p.subject} from the group</>} />
  ),

  'modbot.ai-moderation.group-remove': (p) => (
    <AutoModAction
      p={p}
      did={<>removed {p.subject} from the group</>}
      tried={<>remove {p.subject} from the group</>}
    />
  ),

  'modbot.ai-moderation.rule.change': (p) => <>{ruleChange(p)}.</>,

  'modbot.ai-moderation.rule.pause': (p) => (
    <>
      {rule(p.text('ruleKind'), p.text('ruleName'))} paused itself
      {p.text('reason') ? <>: {p.text('reason')}</> : null}.
    </>
  ),

  'modbot.ai.acknowledge': (p) => <>{p.actor} confirmed what member text Modbot may send to the AI provider.</>,

  // ── Bans and roles copied between VRChat and Discord ────────────────────────────────────────
  'modbot.copy.ban': (p) =>
    p.text('direction') === 'to-vrchat' ? (
      <>
        Modbot banned {p.subject} from the group, because they were banned on Discord
        {p.text('discordReason') ? <>: “{p.text('discordReason')}”</> : null}.
      </>
    ) : p.text('by') ? (
      <>Modbot banned {p.subject} from the Discord server, because {p.text('by')} banned them in Modbot.</>
    ) : (
      <>Modbot banned {p.subject} from the Discord server, because they were banned from the group.</>
    ),

  'modbot.copy.unban': (p) =>
    p.text('direction') === 'to-vrchat' ? (
      <>Modbot lifted the ban on {p.subject} in the group, because it was lifted on Discord.</>
    ) : p.text('by') ? (
      <>Modbot lifted the ban on {p.subject} on the Discord server, because {p.text('by')} unbanned them in Modbot.</>
    ) : (
      <>Modbot lifted the ban on {p.subject} on the Discord server, because it was lifted in the group.</>
    ),

  'modbot.copy.remove': (p) => (
    <>Modbot removed {p.subject} from the Discord server, because they were banned from the group.</>
  ),

  'modbot.copy.role.give': (p) =>
    p.text('why') === 'staff-role' ? (
      <>
        Modbot gave {p.subject} {named(p.text('roleName'), 'Discord role')}, to match their Modbot role{' '}
        {p.text('modbotRoleName') ?? ''}.
      </>
    ) : p.entry.subjectPlatform === 'Discord' ? (
      <>
        Modbot gave {p.subject} {named(p.text('roleName'), 'Discord role')}, to match their role in the group.
      </>
    ) : (
      <>
        Modbot gave {p.subject} {named(p.text('roleName'), 'group role')}, to match their role on Discord.
      </>
    ),

  'modbot.copy.role.take': (p) =>
    p.text('why') === 'staff-role' ? (
      <>
        Modbot took {named(p.text('roleName'), 'Discord role')} away from {p.subject}, to match their Modbot roles.
      </>
    ) : p.text('because') === 'unlinked' ? (
      <>
        Modbot took {named(p.text('roleName'), 'Discord role')} away from {p.subject}, because their accounts were
        unlinked.
      </>
    ) : p.entry.subjectPlatform === 'Discord' ? (
      <>
        Modbot took {named(p.text('roleName'), 'Discord role')} away from {p.subject}, to match their roles in the
        group.
      </>
    ) : (
      <>
        Modbot took {named(p.text('roleName'), 'group role')} away from {p.subject}, to match their roles on
        Discord.
      </>
    ),

  // The ban copy says which kind it was; the role copy carries the role instead.
  'modbot.copy.failed': (p) => (
    <>
      {p.text('kind') && p.text('by') ? (
        <>
          Modbot could not {p.text('kind') === 'unban' ? 'lift the ban on' : 'ban'} {p.subject} on the Discord server
          after {p.text('by')} {p.text('kind') === 'unban' ? 'unbanned' : 'banned'} them in Modbot
        </>
      ) : p.text('kind') ? (
        <>
          Modbot could not copy {p.text('kind') === 'unban' ? 'the unban of' : 'the ban on'} {p.subject} to{' '}
          {p.text('direction') === 'to-vrchat' ? 'the group' : 'the Discord server'}
        </>
      ) : (
        <>
          Modbot could not change {p.subject}'s {p.text('roleName') ? <>role {p.text('roleName')}</> : 'paired role'}{' '}
          to match the other side
        </>
      )}
      {p.text('error') ? <>: {p.text('error')}</> : null}.
    </>
  ),

  'modbot.copy.disagree': (p) => (
    <>
      {p.subject} has a paired role only {p.text('heldIn') === 'discord' ? 'on Discord' : 'in the group'}, and
      neither side decides that pair, so Modbot changed nothing.
    </>
  ),

  // ── Invites Modbot sent on its own ──────────────────────────────────────────────────────────
  'modbot.group.auto-invite': (p) => {
    const minutes = p.entry.data?.['minutesInInstance']
    const atLeast = p.entry.data?.['seenArriving'] === false ? 'at least ' : ''
    return (
      <>
        Modbot invited {p.subject} to the group
        {p.entry.data?.['afterLinking'] === true ? ' after they linked their accounts' : null}
        {typeof minutes === 'number' ? (
          <>
            {' '}
            after {atLeast}
            {duration(minutes * 60)}
          </>
        ) : null}
        {p.place ? <> in {p.place}</> : null}.
      </>
    )
  },

  'modbot.group.auto-invite.failed': (p) => (
    <>
      Modbot could not invite {p.subject} to the group
      {p.text('problem') ? <>: {p.text('problem')}</> : null}.
    </>
  ),

  // ── The group's own page, changed from Modbot ───────────────────────────────────────────────
  // The same `changed` shape VRChat's own group.update entries carry, so it reads the same way:
  // each field with what it was and what it became, lists as what was added and taken away.
  'modbot.group.profile.change': (p) => (
    <>
      {p.actor} changed the group's profile<Changed changed={p.changed} />.
      <ChangedLists changed={p.changed} />
    </>
  ),

  'modbot.group.post.create': (p) => (
    <>
      {p.actor} posted<Quoted value={p.text('title')} /> to the group
      {p.entry.data?.['notified'] === true ? ' and notified its members' : null}.
    </>
  ),

  'modbot.group.post.change': (p) => (
    <>
      {p.actor} changed the group post<Quoted value={p.text('title')} />.
    </>
  ),

  'modbot.group.post.delete': (p) => (
    <>
      {p.actor} deleted the group post<Quoted value={p.text('title')} />.
    </>
  ),

  // ── Messages to everyone in a group instance ────────────────────────────────────────────────
  'modbot.group.announcement.schedule': (p) => (
    <>
      {p.actor} scheduled the instance announcement<Quoted value={p.text('title')} />.
    </>
  ),

  'modbot.group.announcement.cancel': (p) => (
    <>
      {p.actor} cancelled the instance announcement<Quoted value={p.text('title')} />.
    </>
  ),

  'modbot.group.announcement.send': (p) =>
    p.hasActor ? (
      <>
        {p.actor} sent the instance announcement<Quoted value={p.text('title')} />.
      </>
    ) : (
      <>
        Sent the instance announcement<Quoted value={p.text('title')} />.
      </>
    ),

  'modbot.group.announcement.fail': (p) => (
    <>
      The instance announcement<Quoted value={p.text('title')} />{' '}
      {p.text('state') === 'refused' ? 'was refused by VRChat' : 'was not sent'}
      {p.text('error') ? <> ({p.text('error')})</> : null}.
    </>
  ),

  'modbot.group.role.create': (p) => {
    const permissions = p.entry.data?.['permissions']
    const count = Array.isArray(permissions) ? permissions.length : null
    return (
      <>
        {p.actor} created the group role<Quoted value={p.text('name')} />
        {count !== null ? <> with {count === 1 ? '1 permission' : `${count} permissions`}</> : null}.
      </>
    )
  },

  'modbot.group.role.change': (p) => (
    <>
      {p.actor} changed the group role<Quoted value={p.text('name')} />
      <Changed changed={p.changed} />.
      <ChangedLists changed={p.changed} />
    </>
  ),

  'modbot.group.role.delete': (p) => (
    <>
      {p.actor} deleted the group role<Quoted value={p.text('name')} />.
    </>
  ),

  'modbot.group.invite.cancel': (p) => <>{p.actor} cancelled the group's invite to {p.subject}.</>,

  'modbot.group.invite.create': (p) => <>{p.actor} invited {p.subject} to the group.</>,

  'modbot.group.role.give': (p) => (
    <>
      {p.actor} gave {p.subject} the group role<Quoted value={p.text('roleName')} />.
    </>
  ),

  'modbot.group.role.take': (p) => (
    <>
      {p.actor} took the group role<Quoted value={p.text('roleName')} /> away from {p.subject}.
    </>
  ),

  'modbot.group.gallery.image.delete': (p) => (
    <>
      {p.actor} removed an image from the gallery<Quoted value={p.text('galleryName')} />.
    </>
  ),

  'modbot.group.gallery.image.add': (p) => (
    <>
      {p.actor} added {p.text('submittedByName') ?? 'a member'}'s picture to the gallery<Quoted value={p.text('galleryName')} />.
    </>
  ),

  // ── Everything else Modbot does ─────────────────────────────────────────────────────────────
  'modbot.import.done': (p) => {
    const file = p.text('fileName') ?? 'a file'
    const from = p.text('source') ? <> from {p.text('source')}</> : null

    if (p.text('status') === 'Failed')
      return (
        <>
          {p.actor}'s import of {file}
          {from} failed.
        </>
      )

    const counts = importCounts(p.entry.data)
    return (
      <>
        {p.actor} imported {file}
        {from}
        {counts ? <>: {counts}</> : null}.
      </>
    )
  },

  'modbot.insight.alert': (p) => {
    const now = p.entry.data?.['now']
    const normal = p.entry.data?.['normal']
    const numbers = typeof now === 'number' && typeof normal === 'number'

    return (
      <>
        {p.text('label') ?? 'Something Modbot watches'} was unusually {numbers && now < normal ? 'low' : 'high'}
        {p.text('where') ? <> in {p.text('where')}</> : null}
        {numbers ? (
          <>
            : {now.toLocaleString()}, where {normal.toLocaleString()} is normal
          </>
        ) : null}
        .{p.text('text') ? <> {p.text('text')}</> : null}
      </>
    )
  },

  'modbot.user.delete': (p) => (
    <>
      {p.actor} deleted the Modbot account {p.text('was') ?? p.subject}.
    </>
  ),

  'modbot.user.updates.subscribe': (p) => <>{p.subject} asked Modbot Cloud for news about updates.</>,

  // ── Something Modbot has no name for ────────────────────────────────────────────────────────
  'modbot.unrecognised': (p) => <Unrecognised parts={p} />,
}

/**
 * Sentences looked up by the source's own word for an event.
 *
 * Empty today, and the point of it is that it can stop being. A fact recorded before Modbot knew a
 * word is stored as `modbot.unrecognised` with the word in `typeRaw`; putting the word here makes
 * every such row, however old, read properly the next time somebody opens the page. No job runs,
 * and no stored fact is touched.
 */
const RAW: Record<string, Sentence> = {}

/**
 * An event Modbot has no name for yet, said plainly, with what VRChat actually sent underneath.
 *
 * The row is not a failure and must not read like one: the event happened, Modbot recorded all of
 * it, and only the wording is missing. The raw event is shown so a moderator can read what
 * happened without waiting for anybody to add a sentence.
 */
function Unrecognised({ parts: p }: { parts: Parts }) {
  const eventType = p.text('eventType') ?? p.entry.typeRaw
  const payload = p.entry.data?.['auditData'] ?? p.entry.data

  return (
    <>
      <span>Modbot doesn't recognise this event yet.</span>{' '}
      {p.hasActor ? <>{p.actor} did it to {p.subject}. </> : <>It is about {p.subject}. </>}
      {p.entry.description && <span className="text-muted-foreground">{p.entry.description} </span>}

      <details className="group mt-1">
        <summary className="flex w-fit max-w-full cursor-pointer list-none items-center gap-1 rounded-sm text-muted-foreground hover:text-foreground focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-ring [&::-webkit-details-marker]:hidden">
          <ChevronRight
            className="size-3.5 shrink-0 transition-transform group-open:rotate-90 motion-reduce:transition-none"
            aria-hidden
          />
          <span className="min-w-0">
            VRChat called it{' '}
            {eventType ? <span className="font-mono">{eventType}</span> : 'nothing at all'}. Show what it sent
          </span>
        </summary>
        <JsonView className="mt-1" title="Event" value={payload ?? {}} />
      </details>
    </>
  )
}

/**
 * A type with no sentence written for it.
 *
 * Says what it can from the columns every fact has, and prints the type verbatim rather than a
 * friendly guess: an invented description of something nobody has described is worse than an
 * ugly true one, and the ugliness is what gets a sentence written.
 */
function fallback(p: Parts): React.ReactNode {
  return (
    <>
      {p.hasActor ? <>{p.actor} · </> : null}
      <span className="font-mono">{p.entry.type}</span> · {p.subject}
      {p.place ? <> in {p.place}</> : null}
      {p.entry.description ? <>. {p.entry.description}</> : null}
    </>
  )
}

/** How open an instance is, in a word a member would use. */
function access(groupAccessType: string | null): React.ReactNode {
  if (!groupAccessType) return null

  // A word this build has not seen is shown as VRChat wrote it. It is still the real answer.
  const words: Record<string, string> = {
    members: 'group members only',
    plus: 'members and their friends',
    public: 'anyone',
  }

  return <>, open to {words[groupAccessType] ?? groupAccessType}</>
}

/** The reason labels on a case file fact, as one phrase. */
function reasons(p: Parts): string | null {
  const labels = p.entry.data?.['reasonLabels']
  if (!Array.isArray(labels) || labels.length === 0) return null

  return labels.filter((l): l is string => typeof l === 'string').join(', ') || null
}

// ── Helpers for Modbot's own sentences ────────────────────────────────────────────────────────

/** A payload value that is an object, or null. */
function record(value: unknown): Record<string, unknown> | null {
  return value && typeof value === 'object' && !Array.isArray(value) ? (value as Record<string, unknown>) : null
}

/** A moment from a payload, in the reader's own time, with its weekday: "Fri, Sep 25, 1:00 PM". */
function when(iso: string | null): string | null {
  if (!iso || Number.isNaN(Date.parse(iso))) return null
  return dateTimeWithWeekday(iso)
}

const DAY_NAMES: Record<string, string> = {
  MO: 'Monday',
  TU: 'Tuesday',
  WE: 'Wednesday',
  TH: 'Thursday',
  FR: 'Friday',
  SA: 'Saturday',
  SU: 'Sunday',
}

/** ", repeating every Monday and Friday" for a repeating event; nothing for a one-off. */
function repeats(data: Record<string, unknown> | null): React.ReactNode {
  return data && data['repeat'] && data['repeat'] !== 'none' ? `, repeating ${repeatWords(data)}` : null
}

/**
 * "every Monday and Friday", "every 2 weeks on Monday", "every day, 6 times", or "not at all".
 * Facts from before 2026-10-02 carry no `repeatEvery` or `repeatTimes`, and read as every one.
 */
function repeatWords(data: Record<string, unknown>): string {
  const repeat = data['repeat']
  const every = typeof data['repeatEvery'] === 'number' && data['repeatEvery'] > 1 ? data['repeatEvery'] : 1
  const times = typeof data['repeatTimes'] === 'number' ? `, ${data['repeatTimes']} times` : ''

  if (repeat === 'daily') return (every > 1 ? `every ${every} days` : 'every day') + times
  if (repeat === 'monthly') return (every > 1 ? `every ${every} months` : 'every month') + times
  if (repeat !== 'weekly') return 'not at all'

  const days = typeof data['repeatDays'] === 'string' ? data['repeatDays'] : ''
  const named = days
    .split(',')
    .map((d) => DAY_NAMES[d.trim()])
    .filter((d): d is string => !!d)

  if (every > 1) return `every ${every} weeks${named.length > 0 ? ` on ${list(named)}` : ''}${times}`

  return (named.length > 0 ? `every ${list(named)}` : 'every week') + times
}

/** "a, b and c". */
function list(items: string[]): string {
  if (items.length <= 1) return items.join('')
  return `${items.slice(0, -1).join(', ')} and ${items[items.length - 1]}`
}

/**
 * How one field of a thing is said when it changes.
 *
 * A bare string names the field and nothing more, for values no sentence can hold (a description,
 * a rule tree). `show` says the value, and the change reads "who can join from group members only
 * to anyone". `toggle` is for on/off fields. `say` is for fields whose change needs its own words.
 */
type Say =
  | string
  | { word: string; show: (value: unknown) => string }
  | { toggle: string }
  | {
      say: (before: unknown, after: unknown, whole: Record<string, unknown>, wholeBefore: Record<string, unknown>) => string
    }

/**
 * What changed between two copies of a thing, each as a short phrase with its values.
 *
 * Fields not listed are left out on purpose: `state` is said by the sentence itself, and
 * `seedPromise` is not something anybody edits. Two fields that change together, like a start
 * and an end, say the same phrase and are said once.
 */
function differences(
  before: Record<string, unknown> | null,
  after: Record<string, unknown> | null,
  fields: Record<string, Say>,
): string[] {
  if (!before || !after) return []

  const phrases = Object.entries(fields)
    .filter(([key]) => JSON.stringify(before[key] ?? null) !== JSON.stringify(after[key] ?? null))
    .map(([key, how]) => {
      const was = before[key]
      const now = after[key]

      if (typeof how === 'string') return how
      if ('toggle' in how) return `${now ? 'turned on' : 'turned off'} ${how.toggle}`
      if ('say' in how) return how.say(was, now, after, before)
      return `${how.word} from ${clipped(how.show(was))} to ${clipped(how.show(now))}`
    })

  return [...new Set(phrases)]
}

/** A value as plain text, or "none". */
const plain = (value: unknown): string =>
  value === null || value === undefined || value === '' ? 'none' : String(value)

/** A title or name, in quotes. */
const quoted = (value: unknown): string => (typeof value === 'string' && value ? `“${value}”` : 'none')

/** A moment, in the reader's own time. */
const moment = (value: unknown): string => (typeof value === 'string' ? (when(value) ?? value) : 'none')

/** "Sat, Sep 26, 8:00 PM–10:00 PM" within a day, both moments in full across midnight. */
function span(start: unknown, end: unknown): string {
  if (typeof start !== 'string' || typeof end !== 'string') return moment(start)
  const from = new Date(start)
  const to = new Date(end)
  return from.toDateString() === new Date(to.getTime() - 1).toDateString()
    ? `${moment(start)}–${timeOfDay(end)}`
    : `${moment(start)} – ${moment(end)}`
}

/**
 * How an event's time changed between two copies of it: moved (the start changed, and the end with
 * it or not), or only the end. Null when neither did.
 */
function timeChange(before: Record<string, unknown>, after: Record<string, unknown>): { moved: boolean; from: string; to: string } | null {
  if (before['startsAt'] !== after['startsAt'])
    return { moved: true, from: span(before['startsAt'], before['endsAt']), to: span(after['startsAt'], after['endsAt']) }

  if (before['endsAt'] !== after['endsAt']) {
    const sameDay =
      typeof before['endsAt'] === 'string' &&
      typeof after['endsAt'] === 'string' &&
      new Date(before['endsAt']).toDateString() === new Date(after['endsAt']).toDateString()
    const show = (v: unknown) => (sameDay && typeof v === 'string' ? timeOfDay(v) : moment(v))
    return { moved: false, from: show(before['endsAt']), to: show(after['endsAt']) }
  }

  return null
}

/** The time change as one phrase among others: "moved it from … to …", or "the end, from … to …". */
function timePhrase(before: Record<string, unknown>, after: Record<string, unknown>): string {
  const change = timeChange(before, after)
  if (!change) return 'the time'
  return change.moved ? `moved it from ${change.from} to ${change.to}` : `the end, from ${change.from} to ${change.to}`
}

const ACCESS_WORDS: Record<string, string> = {
  members: 'group members only',
  plus: 'members and their friends',
  public: 'anyone',
}

const CALENDAR_FIELDS: Record<string, Say> = {
  title: { word: 'the title', show: quoted },
  description: 'the description',
  imageUrl: 'the picture',
  vrchatImageId: 'the picture',
  category: { word: 'the category', show: plain },
  // A start and an end that change together say one phrase, and are said once.
  startsAt: { say: (_, __, after, before) => timePhrase(before, after) },
  endsAt: { say: (_, __, after, before) => timePhrase(before, after) },
  timeZone: { word: 'the time zone', show: plain },
  repeat: { say: (_, __, whole) => `how it repeats, now ${repeatWords(whole)}` },
  repeatDays: { say: (_, __, whole) => `how it repeats, now ${repeatWords(whole)}` },
  repeatEvery: { say: (_, __, whole) => `how it repeats, now ${repeatWords(whole)}` },
  repeatUntil: { word: 'the last date', show: plain },
  repeatTimes: { word: 'how many times it repeats', show: plain },
  worldId: { say: (was, now) => (now ? (was ? 'the world' : 'a world added') : 'the world taken off') },
  worldListId: { say: (_, now) => (now ? 'the world list' : 'the world list taken off') },
  accessType: { word: 'who can join', show: (v) => ACCESS_WORDS[String(v)] ?? plain(v) },
  region: { word: 'the region', show: (v) => plain(v).toUpperCase() },
  languages: { word: 'the languages', show: plain },
  platforms: { word: 'the platforms', show: plain },
  tags: { word: 'the tags', show: plain },
  visibility: { word: 'who can see it', show: plain },
  notifyMembers: { toggle: 'notifying members' },
  featured: { toggle: 'Featured' },
  publishToVRChat: { toggle: "VRChat's calendar" },
  publishToDiscord: { toggle: 'the Discord event' },
  postToChannel: { toggle: 'the channel post' },
  channelId: 'the channel',
  postColour: 'the post colour',
  autoOpen: { toggle: 'opening the instance' },
  openMinutesBefore: { word: 'how early the instance opens', show: (v) => (typeof v === 'number' ? lengthOfTime(v) : plain(v)) },
  inviteHost: 'the host',
  inviteStaff: 'the staff',
  inviteList: 'the invite list',
  announceFirstJoinInDiscord: { toggle: 'the Discord post when the first person joins' },
  announceFirstJoinInVRChat: { toggle: 'the VRChat post when the first person joins' },
  announceFirstJoinOnBluesky: { toggle: 'the Bluesky reply when the first person joins' },
}

const GIVEAWAY_FIELDS: Record<string, Say> = {
  name: { word: 'the name', show: quoted },
  prize: { word: 'the prize', show: plain },
  opensAt: { word: 'when it opens', show: moment },
  closesAt: { word: 'when it closes', show: moment },
  drawAt: { word: 'when it is drawn', show: (v) => (v ? moment(v) : 'by hand') },
  winnerCount: { word: 'the number of winners', show: plain },
  entryWay: { word: 'how to enter', show: (v) => (v === 'react' ? 'reacting' : plain(v)) },
  emoji: { word: 'the emoji', show: plain },
  rules: 'who can enter',
  exclusions: 'who is left out',
  weighting: { word: 'the odds', show: (v) => (v === 'uniform' ? 'equal' : fieldName(plain(v))) },
  weightCap: 'the odds',
  postToChannel: { toggle: 'the channel post' },
  channelId: 'the channel',
}

const WEBHOOK_FIELDS: Record<string, Say> = {
  name: { word: 'the name', show: quoted },
  url: { word: 'the address', show: plain },
  eventTypes: { word: 'the events it sends', show: plain },
  subjects: 'the people it follows',
}

/**
 * Permissions as Discord's own settings name them: "ManageGuild" is "Manage Server" there, and
 * "ModerateMembers" is "Timeout Members". Stored as Discord.Net's names, which no moderator sees.
 * A name this build does not know is spelled out from the stored one.
 */
const DISCORD_PERMISSIONS: Record<string, string> = {
  AddReactions: 'Add Reactions',
  Administrator: 'Administrator',
  AttachFiles: 'Attach Files',
  BanMembers: 'Ban Members',
  BypassSlowmode: 'Bypass Slowmode',
  ChangeNickname: 'Change Nickname',
  Connect: 'Connect',
  CreateEvents: 'Create Events',
  CreateGuildExpressions: 'Create Expressions',
  CreateInstantInvite: 'Create Invite',
  CreatePrivateThreads: 'Create Private Threads',
  CreatePublicThreads: 'Create Public Threads',
  DeafenMembers: 'Deafen Members',
  EmbedLinks: 'Embed Links',
  KickMembers: 'Kick Members',
  ManageChannels: 'Manage Channels',
  ManageEmojisAndStickers: 'Manage Expressions',
  ManageEvents: 'Manage Events',
  ManageGuild: 'Manage Server',
  ManageMessages: 'Manage Messages',
  ManageNicknames: 'Manage Nicknames',
  ManageRoles: 'Manage Roles',
  ManageThreads: 'Manage Threads and Posts',
  ManageWebhooks: 'Manage Webhooks',
  MentionEveryone: 'Mention @everyone, @here, and All Roles',
  ModerateMembers: 'Timeout Members',
  MoveMembers: 'Move Members',
  MuteMembers: 'Mute Members',
  PinMessages: 'Pin Messages',
  PrioritySpeaker: 'Priority Speaker',
  ReadMessageHistory: 'Read Message History',
  RequestToSpeak: 'Request to Speak',
  SendMessages: 'Send Messages and Create Posts',
  SendMessagesInThreads: 'Send Messages in Threads and Posts',
  SendPolls: 'Create Polls',
  SendTTSMessages: 'Send Text-to-Speech Messages',
  SendVoiceMessages: 'Send Voice Messages',
  SetVoiceChannelStatus: 'Set Voice Channel Status',
  Speak: 'Speak',
  StartEmbeddedActivities: 'Use Activities',
  Stream: 'Video',
  UseApplicationCommands: 'Use Application Commands',
  UseClydeAI: 'Use Clyde AI',
  UseExternalApps: 'Use External Apps',
  UseExternalEmojis: 'Use External Emoji',
  UseExternalSounds: 'Use External Sounds',
  UseExternalStickers: 'Use External Stickers',
  UseSoundboard: 'Use Soundboard',
  UseVAD: 'Use Voice Activity',
  ViewAuditLog: 'View Audit Log',
  ViewChannel: 'View Channels',
  ViewGuildInsights: 'View Server Insights',
  ViewMonetizationAnalytics: 'View Server Subscription Insights',
}

/** The stored permission names, as Discord's settings show them. */
function permissions(value: unknown): string[] {
  if (!Array.isArray(value)) return []

  return value
    .filter((v): v is string => typeof v === 'string')
    .map((v) => DISCORD_PERMISSIONS[v] ?? v.replace(/([a-z0-9])([A-Z])/g, '$1 $2'))
}

/** "Modbot could not add “Movie night” to VRChat's calendar", for each place an event goes. */
function publishFailure(place: string | null, action: string | null, title: React.ReactNode): React.ReactNode {
  if (place === 'discordEvent') return <>Modbot could not publish{title} as a Discord event</>
  if (place === 'channelPost') return <>Modbot could not post{title} in the Discord channel</>

  if (place === 'googleCalendar') {
    if (action === 'update') return <>Modbot could not update{title} on Google Calendar</>
    if (action === 'delete') return <>Modbot could not take{title} off Google Calendar</>
    if (action === 'date') return <>Modbot could not change one date of{title} on Google Calendar</>
    return <>Modbot could not add{title} to Google Calendar</>
  }

  if (action === 'update') return <>Modbot could not update{title} on VRChat's calendar</>
  if (action === 'delete') return <>Modbot could not take{title} off VRChat's calendar</>
  return <>Modbot could not add{title} to VRChat's calendar</>
}

function published(place: string | null, title: React.ReactNode): React.ReactNode {
  if (place === 'discordEvent') return <>Modbot published{title} as a Discord event</>
  if (place === 'channelPost') return <>Modbot posted{title} in the Discord channel</>
  if (place === 'cancelPost') return <>Modbot posted in the Discord channel that{title} is cancelled</>
  if (place === 'googleCalendar') return <>Modbot added{title} to Google Calendar</>
  return <>Modbot added{title} to VRChat's calendar</>
}

function takenDown(place: string | null, title: React.ReactNode): React.ReactNode {
  if (place === 'discordEvent') return <>Modbot ended the Discord event for{title}</>
  // A post is deleted when it is unticked and kept with its last word when the event ends, and
  // either way Modbot is done with it.
  if (place === 'channelPost') return <>Modbot stopped updating the post for{title} in the Discord channel</>
  if (place === 'googleCalendar') return <>Modbot took{title} off Google Calendar</>
  return <>Modbot took{title} off VRChat's calendar</>
}

/** "as a Discord event", "in the Discord channel", "on VRChat's calendar". */
function placeName(place: string | null): string {
  if (place === 'discordEvent') return 'as a Discord event'
  if (place === 'channelPost' || place === 'cancelPost') return 'in the Discord channel'
  if (place === 'googleCalendar') return 'on Google Calendar'
  return "on VRChat's calendar"
}

/** "Ada, Mira and Sam" out of a draw's winners, first place first. */
function winnerNames(value: unknown): string | null {
  if (!Array.isArray(value) || value.length === 0) return null

  const names = value
    .map((w) => record(w))
    .filter((w): w is Record<string, unknown> => w !== null)
    .sort((a, b) => (Number(a['rank']) || 0) - (Number(b['rank']) || 0))
    .map((w) => (typeof w['name'] === 'string' && w['name'] ? w['name'] : 'somebody'))

  return names.length > 0 ? list(names) : null
}

/** "The term list “Slurs”", or "the topic “Scams”" mid-sentence. */
function rule(kind: string | null, name: string | null, capital = true): React.ReactNode {
  const what = kind === 'termList' ? 'term list' : kind === 'topic' ? 'topic' : 'rule'

  if (!name) return `${capital ? 'An' : 'an'} AutoMod ${what}`

  return (
    <>
      {capital ? 'The' : 'the'} {what}
      <Quoted value={name} />
    </>
  )
}

/** Where AutoMod read something, said the way a person would. */
function targetWord(target: string | null): string {
  const words: Record<string, string> = {
    discordMessage: 'Discord message',
    displayName: 'display name',
    bio: 'bio',
    status: 'status',
    pronouns: 'pronouns',
  }

  if (!target) return 'words'
  return words[target] ?? fieldName(target)
}

/** The names of the rules that made AutoMod act, from an action fact. */
function actingRules(value: unknown): string[] {
  if (!Array.isArray(value)) return []

  return value
    .map((r) => record(r)?.['ruleName'])
    .filter((n): n is string => typeof n === 'string' && n.length > 0)
}

/**
 * Something AutoMod did, or tried to do. The fact is written either way, so `done` decides which
 * sentence it is.
 */
function AutoModAction({ p, did, tried }: { p: Parts; did: React.ReactNode; tried: React.ReactNode }) {
  const names = actingRules(p.entry.data?.['rules'])
  const because =
    names.length > 0 ? ` because of ${names.length === 1 ? 'the rule' : 'the rules'} ${list(names.map((n) => `“${n}”`))}` : null

  if (p.entry.data?.['done'] === false)
    return (
      <>
        AutoMod tried to {tried}
        {because} but could not{p.text('error') ? <>: {p.text('error')}</> : null}.
      </>
    )

  return (
    <>
      AutoMod {did}
      {because}.
    </>
  )
}

/** A change to an AutoMod rule or to AutoMod's settings, by what kind of change it was. */
function ruleChange(p: Parts): React.ReactNode {
  const change = p.text('change')

  if (p.text('ruleKind') === 'settings') {
    if (change === 'switched-on') return <>{p.actor} switched AutoMod on</>
    if (change === 'switched-off') return <>{p.actor} switched AutoMod off</>
    return <>{p.actor} changed AutoMod's settings</>
  }

  const it = rule(p.text('ruleKind'), p.text('ruleName'), false)

  switch (change) {
    case 'created':
      return <>{p.actor} created {it}</>
    case 'deleted':
      return <>{p.actor} deleted {it}</>
    case 'added-from-hub':
      return <>{p.actor} added {it} from the shared lists</>
    case 'updated-from-hub':
      return <>{p.actor} updated {it} from the shared lists</>
    case 'act-without-test':
      return <>{p.actor} let {it} act without testing it first</>
    case 'trial-ended':
      return <>{p.actor} ended the test of {it}, so it now acts</>
    case 'resumed':
      return <>{p.actor} started {it} again after it paused itself</>
    default:
      return <>{p.actor} changed {it}</>
  }
}

/** "12 added, 3 already known, 1 rejected" for an import, leaving out the zeros. */
function importCounts(data: Record<string, unknown> | null): string | null {
  const counts: [string, string][] = [
    ['imported', 'added'],
    ['alreadyKnown', 'already known'],
    ['skipped', 'skipped'],
    ['rejected', 'rejected'],
  ]

  const said = counts.flatMap(([key, word]) => {
    const n = data?.[key]
    return typeof n === 'number' && n > 0 ? [`${n.toLocaleString()} ${word}`] : []
  })

  return said.length > 0 ? said.join(', ') : null
}
