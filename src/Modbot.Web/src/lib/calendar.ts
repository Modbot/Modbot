import { DEFAULT_BLUESKY_BEFORE, type CalendarReady } from './calendarPlaces.ts'
import type { BlueskyPostPreview } from './postRules.ts'
import type { GoogleShowAs } from './googleColours.ts'
import type { CalendarSameEvents } from './calendarWarnings.ts'
import { dateTimeWithWeekday } from './format.ts'
import { ApiError, http, type InstanceRow, type MissingGroupPermission, type PersonSeen, type PlaceCounts } from './api.ts'

/** The event's own state (calendar design §2.1). */
export type CalendarEventState = 'draft' | 'scheduled' | 'open' | 'finished' | 'cancelled'

/**
 * `cancelPost` is the message a cancel posts in the channel when it was ticked. `googleCalendar` is the
 * event on the Google calendar in Settings (Google Calendar design, step 2). `blueskyAnnouncement`, `bluesky`
 * (the reminder) and `blueskyCancelled` are the event's Bluesky posts, read from those posts and not from
 * places of their own.
 */
export type CalendarPlaceName =
  | 'vrchat'
  | 'discordEvent'
  | 'channelPost'
  | 'cancelPost'
  | 'googleCalendar'
  | 'blueskyAnnouncement'
  | 'bluesky'
  | 'blueskyCancelled'
  | 'twitchSchedule'

/** `skipped`: a Bluesky announcement that was not sent for being too close to the start. */
export type CalendarPlaceState = 'waiting' | 'published' | 'failed' | 'removed' | 'skipped'

export type CalendarRepeat = 'none' | 'daily' | 'weekly' | 'monthly'

export type CalendarPlace = {
  place: CalendarPlaceName
  state: CalendarPlaceState
  error: string | null
  errorAt: string | null
  updatedAt: string
  missingGroupPermission?: MissingGroupPermission | null
  /** It failed, and `tryAgain` sends it again without an edit. */
  canTryAgain?: boolean
  /**
   * VRChat only: Modbot sent nothing because of what it found first. Every problem, in order; a
   * missing permission is in `missingGroupPermission` instead, shown before them.
   */
  problems?: string[] | null
  /** Google Calendar only, while published: the event's address on Google, for **Open**. */
  link?: string | null
  /** Google Calendar only: one line on the last change brought in from Google or overruled. Bluesky, while skipped: why it was not sent. */
  note?: string | null
  /** Bluesky only, while it waits: when its post goes. */
  sendAt?: string | null
}

export type CalendarOpening = {
  occurrenceStartsAt: string
  attemptedAt: string
  instanceId: string | null
  joinLink: string | null
  closed: boolean
  error: string | null
  /** What Discord said when the post for the first person was refused. */
  firstJoinDiscordPostError?: string | null
  /** What VRChat said when the group post for the first person was refused. */
  firstJoinVRChatPostError?: string | null
  /** Why no Bluesky reply was made for the first person, or what Bluesky said when it refused it. */
  firstJoinBlueskyPostError?: string | null
  /** VRChat gave no clear answer, and Modbot is looking for an instance it may have made. */
  checking?: boolean
  /** VRChat made the instance, whether or not Modbot has it on record yet. */
  instanceMade?: boolean
}

/** One date of an event (calendar design §2.2). */
export type CalendarOccurrence = {
  startsAt: string
  endsAt: string
  /** When the repeat says this date starts; what a change to this one date names it by. */
  plannedStartsAt: string
  /** The date's own title, when it was given one. */
  title?: string | null
  /** The date's own description, when it was given one. */
  description?: string | null
  /** What VRChat said when it refused this date's own change. */
  vrChatError?: string | null
  /** What Google said when it refused this date's own change. */
  googleError?: string | null
  /** A line for this date's own change that was not sent ("VRChat can't change an event that has started"): not a failure. */
  vrChatNote?: string | null
  /**
   * What the event says on this date, in the shape the event form sends: the series' values with the date's
   * own laid over them. Filled in the event's lists only for a date that keeps values of its own, and always
   * when the date is asked for by itself (`calendarApi.date`).
   */
  values?: CalendarEventInput | null
}

/** A change to one date of a repeating event: its times and, when they differ, its own words. */
export type CalendarDateInput = {
  plannedStartsAt: string
  startsAt: string
  endsAt: string
  title: string | null
  description: string | null
  /**
   * The whole form of the date. A field that says what the series says follows the series; any other is the
   * date's own. Left out, the date's own values stay as they are (a drag sends none).
   */
  values?: CalendarEventInput
}
/** How far the current time's invites have got (calendar auto-invite design §10). */
export type CalendarInvites = {
  /** The M in "Invited N of M": everybody on the queue who was not skipped. */
  total: number
  /** The N: VRChat invites and Discord messages that went out. */
  invited: number
  vrChat: number
  discord: number
  couldNotReach: number
  noWay: number
  waiting: number
  stopped: number
  skipped: number
  /** Did not ask for event invites, so nothing was sent. In `total`. */
  notAsked?: number
}

export type CalendarStaffChoice = { id: string; name: string; hasVRChat: boolean; hasDiscord: boolean }

export type CalendarListChoice = { id: string; name: string }

/** Who an event can invite. `lists` is null without See members and See profiles (a template: or Manage templates). */
export type CalendarInviteChoices = { staff: CalendarStaffChoice[]; lists: CalendarListChoice[] | null }

/** One picture of Bluesky's post: a kept picture (as `POST /api/calendar/cover` answered) and its alt text. */
export type BlueskyPicture = { pictureId: string; alt: string }

/**
 * The video of Bluesky's post: a file kept by Modbot (`videoId`, as `POST /api/calendar/bluesky-video` answered)
 * or a link (`url`) fetched as the post goes out, never both, and its alt text. Sent with neither, it takes the video away.
 */
export type BlueskyVideo = { videoId?: string | null; url?: string | null; alt?: string | null }

/**
 * The GIF of Bluesky's post: its address on Klipy's media host, as Klipy gave it, and its alt text. Sent with
 * no address, it takes the GIF away.
 */
export type BlueskyGif = { url?: string | null; alt?: string | null }

export type CalendarEvent = {
  id: string
  title: string
  description: string
  startsAt: string
  endsAt: string
  startsAtLocal: string
  endsAtLocal: string
  timeZone: string
  repeat: CalendarRepeat
  repeatDays: string[]
  repeatUntil: string | null
  worldId: string | null
  worldName: string | null
  worldThumbnailUrl: string | null
  /** The world's full-size picture. Null until Modbot has read it. */
  worldImageUrl: string | null
  /** The platforms the world has a build for, in VRChat's words. Null until Modbot has read them. */
  worldPlatforms: string[] | null
  accessType: string
  region: string
  imageUrl: string | null
  vrChatImageId: string | null
  category: string
  languages: string[]
  platforms: string[]
  tags: string[]
  visibility: string
  notifyMembers: boolean
  publishToVRChat: boolean
  publishToDiscord: boolean
  postToChannel: boolean
  channelId: string | null
  autoOpen: boolean
  openMinutesBefore: number
  state: CalendarEventState
  occurrenceStartsAt: string | null
  occurrenceEndsAt: string | null
  version: number
  createdAt: string
  updatedAt: string
  /** Made on VRChat (on vrchat.com or in the game) and read in by Modbot. */
  madeOnVRChat: boolean
  places: CalendarPlace[]
  opening: CalendarOpening | null
  occurrences: CalendarOccurrence[]
  /** When it was cancelled; its times after that never ran. */
  cancelledAt?: string | null
  /** The world list its world is picked from, date by date; `worldId` is then the current date's. */
  worldListId?: string | null
  worldListName?: string | null
  /** The list has no worlds, so no world can be picked for the event. */
  worldListEmpty?: boolean
  /** Dates of a repeating event cancelled on their own, at their planned times. */
  cancelledDates?: CalendarOccurrence[] | null
  inviteHostUserId?: string | null
  inviteStaffUserIds?: string[] | null
  inviteListId?: string | null
  /** Null when it has no list, or the list is gone. */
  inviteListName?: string | null
  announceFirstJoinInDiscord?: boolean
  announceFirstJoinInVRChat?: boolean
  announceFirstJoinOnBluesky?: boolean
  /** Null before any invites were queued for the current time. */
  invites?: CalendarInvites | null
  /** The Discord role the channel post mentions, pinged once per date; null for none. */
  mentionRoleId?: string | null
  /** The channel post's colour while scheduled, 0xRRGGBB; null for Modbot's violet. */
  postColour?: number | null
  /** How many days, weeks or months apart the repeat falls; 1 for every one. */
  repeatEvery?: number
  /** How many dates the repeat has before it stops; null for no count. */
  repeatTimes?: number | null
  /** Whether VRChat is asked to show it as featured. */
  featured?: boolean
  /** The picture cropped for Discord (calendar design §15.4). Missing from an older server. */
  coverPictureId?: string | null
  /** The pictures of Bluesky's post, first first, up to 4; null when it goes with the cover alone. Missing from an older server. */
  blueskyPictures?: BlueskyPicture[] | null
  /** The video of Bluesky's post, instead of pictures; null for none. Missing from an older server. */
  blueskyVideo?: BlueskyVideo | null
  /** The GIF of Bluesky's post, instead of pictures or a video; null for none. Missing from an older server. */
  blueskyGif?: BlueskyGif | null
  /** Ticked for the Google calendar in Settings. Missing from an older server. */
  publishToGoogle?: boolean
  /** Ticked for the Twitch schedule of the channel in Settings. Missing from an older server. */
  publishToTwitch?: boolean
  /** Google's id of the event's colour on Google Calendar; null for the calendar's own. Missing from an older server. */
  googleColour?: string | null
  /** Whether the event shows as busy or free on Google Calendar. Missing from an older server. */
  googleShowAs?: GoogleShowAs
  /** Each date gets its own Bluesky post. Missing from an older server. */
  publishToBluesky?: boolean
  /** How long before a date starts its Bluesky reminder goes, in minutes; 0 for the start. Missing from an older server. */
  blueskyPostBeforeMinutes?: number
  /** Each date gets a Bluesky post as soon as it is live. Missing from an older server, which has none. */
  blueskyAnnounce?: boolean
  /** Who may reply to Bluesky's post: `['anyone']`, `['nobody']`, or any of followers, following, mentioned. Missing from an older server. */
  blueskyWhoCanReply?: string[]
  /** Quote posts of Bluesky's post are not allowed. Missing from an older server. */
  blueskyQuotesOff?: boolean
  /** The languages Bluesky's post is written in, up to 3 codes; empty for none. Missing from an older server. */
  blueskyLanguages?: string[]
  /** The group roles VRChat shows the event to; null for everyone it is visible to. */
  vrChatRoleIds?: string[] | null
  /** Times the channel streamed on Twitch while the event was on, newest first (Twitch design). */
  twitchStreams?: CalendarTwitchStream[] | null
  /** Each site's own title and description; null says the shared one. Missing from an older server. */
  vrChatTitle?: string | null
  vrChatDescription?: string | null
  discordTitle?: string | null
  discordDescription?: string | null
  googleTitle?: string | null
  googleDescription?: string | null
  blueskyTitle?: string | null
  blueskyDescription?: string | null
  /** The categories made in Modbot that the event carries, by name. Missing from an older server. */
  categories?: CalendarCategory[]
}

/** A category an admin made in Modbot for events, on top of VRChat's own list. */
export type CalendarCategory = { id: string; name: string }

/** A time the channel streamed on Twitch while an event was on. */
export type CalendarTwitchStream = {
  id: string
  startedAt: string
  endedAt: string | null
  title: string | null
  /** The channel's page on Twitch. */
  link: string | null
}

/** What an event with no title is called wherever its title is shown. Only a draft can have none. */
export function titleOf(title: string | null | undefined): string {
  return title?.trim() || 'Untitled event'
}

/**
 * The world to show for one time of an event. An event that picks from a list has a world only for
 * the date it is on now; its other dates show the list instead (world lists design §5).
 */
export function worldAt(event: CalendarEvent, start: Date): { worldId: string; worldName: string | null } | { listName: string } | null {
  if (event.worldListId) {
    const current = event.occurrenceStartsAt !== null && Date.parse(event.occurrenceStartsAt) === start.getTime()
    if (current && event.worldId) return { worldId: event.worldId, worldName: event.worldName }
    return { listName: event.worldListName ?? '' }
  }
  return event.worldId ? { worldId: event.worldId, worldName: event.worldName } : null
}

/**
 * Whether a time of an event has run, or is running, so it has results: started by `now`, not a
 * draft, and not after the event was cancelled (the server has no results for those).
 */
export function hasRun(event: CalendarEvent, start: Date, now: Date): boolean {
  if (event.state === 'draft' || start.getTime() > now.getTime()) return false
  if (event.state === 'cancelled' && event.cancelledAt && start.getTime() >= Date.parse(event.cancelledAt)) return false
  return true
}

/** How long before a time's start Open now is offered: the most an event may open early. */
export const OPEN_NOW_EARLIEST_MINUTES = 120

/**
 * Whether Open now is offered: the event is on, has a world, its current or next time is near or
 * running, and no instance of that time is open or opening.
 */
export function canOpenNow(event: CalendarEvent, now: Date): boolean {
  if (event.state !== 'scheduled' && event.state !== 'open') return false
  if (!event.worldId || !event.occurrenceStartsAt || !event.occurrenceEndsAt) return false

  const start = Date.parse(event.occurrenceStartsAt)
  const end = Date.parse(event.occurrenceEndsAt)
  if (now.getTime() < start - OPEN_NOW_EARLIEST_MINUTES * 60_000 || now.getTime() >= end) return false

  const opening = event.opening
  if (!opening) return true
  if (opening.instanceId) return opening.closed
  // Made, but not on record as an instance: the server would call it open.
  if (opening.instanceMade) return false
  // VRChat may have made one; a second request could make two.
  if (opening.checking) return false
  // A failed attempt, or one with no answer for a minute.
  return !!opening.error || now.getTime() - Date.parse(opening.attemptedAt) >= 60_000
}

export type CalendarView = {
  events: CalendarEvent[]
  canManage: boolean
  categories: string[]
  platforms: string[]
  now: string
  /** See analytics as well: what each time an event ran did, and Past events. */
  canSeeResults?: boolean
  /** Which places are set up (calendar design §14.3). Missing from an older server: taken as set up. */
  ready?: CalendarReady | null
  /** Whether the form may upload a VRChat picture (Settings). Missing from an older server: taken as off. */
  pictureUploads?: boolean
  /** Whether Modbot's VRChat account has VRChat+. Null or missing: not known, and pictures are left as they were. */
  vrChatPlus?: boolean | null
}

/** Which of an event's two Bluesky posts the preview draws: the one made when it goes live, or the one near the start. */
export type BlueskyPostKind = 'announcement' | 'reminder'

/** The event as each place would show it, drawn by the server from the code that sends it (§14.2). */
export type CalendarPreview = {
  /** Null on a server without the Discord bot built in. */
  discordEvent: {
    name: string
    description: string | null
    startsAt: string
    endsAt: string
    location: string
    coverUrl: string | null
  } | null
  channelPost: {
    groupName: string | null
    title: string
    titleLink: string | null
    description: string | null
    colour: number
    /** Discord's own text: `<t:…:F>` times and `[name](address)` links. */
    fields: { name: string; value: string; inline: boolean }[]
    footer: string | null
    pictureUrl: string | null
    buttons: { label: string; url: string }[]
    /** The role mentioned above the card, by name; null for none. */
    mentionRole?: string | null
    /** That role's colour, 0xRRGGBB, zero for none. */
    mentionRoleColour?: number
  } | null
  vrChat: {
    update: boolean
    title: string
    description: string
    startsAt: string
    endsAt: string
    category: string | null
    visibility: string | null
    languages: string[]
    platforms: string[]
    tags: string[]
    imageId: string | null
    repeat: {
      frequency: string
      days: string[]
      until: string | null
      timeZone: string | null
      /** How many days, weeks or months apart. */
      every: number
      /** How many times, counted from where the series sent starts; null for no count. */
      times: number | null
    } | null
    notify: boolean
    featured: boolean
  }
  feed: {
    calendarName: string
    title: string
    notes: string | null
    location: string | null
    startsAt: string
    endsAt: string
    timeZone: string
    repeat: string | null
  }
  /** What the Google calendar in Settings is sent. Missing from an older server. */
  google?: CalendarGooglePreview | null
  /** The Bluesky post for the event's current date. Missing from an older server. */
  bluesky?: BlueskyPostPreview | null
}

/** The event as the Google calendar is sent it (Google Calendar design §3.8). */
export type CalendarGooglePreview = {
  /** The calendar's name as Check found it, or its id; null before one is saved. */
  calendarName: string | null
  title: string
  /** As Google shows it, the world's name and page at the end. */
  description: string | null
  location: string
  startsAt: string
  endsAt: string
  /** The zone Google shows the times in. */
  timeZone: string
  repeat: CalendarGoogleRepeat | null
  /** Only the people the calendar is shared with see it. */
  private: boolean
  /** Google's id of the event's colour; null for the calendar's own. Missing from an older server. */
  colour?: string | null
  /** Busy or free. Missing from an older server. */
  showAs?: GoogleShowAs
}

/** The repeat line Google is sent, in its parts. */
export type CalendarGoogleRepeat = {
  frequency: string
  every: number
  /** `MO` to `SU`, for weekly. */
  days: string[]
  /** The last day a date may start on, `yyyy-MM-dd`, in the event's zone. */
  until: string | null
  times: number | null
}

/** One time an event ran, and what it did. */
export type CalendarOccurrenceResult = {
  eventId: string
  title: string
  startsAt: string
  endsAt: string
  /** The instance it ran in, with the instance popup's own figures; null when there was none. */
  instance: InstanceRow | null
  /** The instance is the one Modbot opened for this time, not one found by world and time. */
  openedByModbot: boolean
  /** Joined the group from when the event opened until a day after it ended. */
  newMembers: number
  joinRequests: number
  /** What a moderator's client saw there; null without ViewAuditLog or with no instance. */
  seen: PlaceCounts | null
}

/** The middle value of each figure over an event's earlier times. */
export type CalendarUsual = {
  times: number
  peakPeople: number | null
  minutesOpen: number | null
  newMembers: number
  joinRequests: number
  peopleSeen: number | null
  minutesSeen: number | null
}

export type CalendarResults = {
  occurrence: CalendarOccurrenceResult
  /** Longest first. Empty without ViewAuditLog. */
  people: PersonSeen[]
  usual: CalendarUsual | null
  canSeeWhoWasThere: boolean
  now: string
}

export type CalendarPast = { occurrences: CalendarOccurrenceResult[]; from: string; now: string }

export type CalendarWorld = { worldId: string; name: string | null; thumbnailUrl: string | null }

export type CalendarFeed = { path: string | null; url: string | null }

/** The public feed's switch and address (calendar design §6.1). `url` is null without a public address. */
export type PublicCalendarFeed = { on: boolean; path: string; url: string | null }

export type CalendarVRChatRead = {
  outcome: 'read' | 'remembered' | 'notConfigured' | 'waiting' | 'failed'
  error: string | null
}

/** A read of VRChat's calendar: the range a page shows, or what the next event needs. */
export type CalendarVRChatReadInput =
  | { from: Date; to: Date; refresh?: boolean }
  | { upcoming: true; refresh?: boolean }

export type CalendarEventInput = {
  title: string
  description: string
  startsAt: string
  endsAt: string
  timeZone: string
  repeat: CalendarRepeat
  repeatDays: string[]
  /** How many days, weeks or months apart, 1 to 52. */
  repeatEvery: number
  repeatUntil: string | null
  /** Stop after this many dates, 1 to 500; null for no count. Not together with `repeatUntil`. */
  repeatTimes: number | null
  worldId: string | null
  accessType: string
  region: string
  imageUrl: string | null
  vrChatImageId: string | null
  category: string
  languages: string[]
  platforms: string[]
  tags: string[]
  visibility: string
  notifyMembers: boolean
  featured: boolean
  publishToVRChat: boolean
  publishToDiscord: boolean
  postToChannel: boolean
  channelId: string | null
  autoOpen: boolean
  openMinutesBefore: number
  draft: boolean
  /** Pick the world from this world list, date by date, instead of `worldId`. */
  worldListId?: string | null
  inviteHostUserId: string | null
  inviteStaffUserIds: string[]
  inviteListId: string | null
  announceFirstJoinInDiscord: boolean
  announceFirstJoinInVRChat: boolean
  announceFirstJoinOnBluesky: boolean
  /** The Discord role the channel post mentions; null for none. */
  mentionRoleId: string | null
  /** The post's colour while scheduled, 0xRRGGBB; null for Modbot's violet. Live, ended and cancelled keep theirs. */
  postColour: number | null
  /** The picture cropped for Discord (calendar design §15.4): the event cover and the post picture. */
  coverPictureId: string | null
  /** The pictures of Bluesky's post, first first, up to 4, each with its alt text; null for the cover alone. */
  blueskyPictures?: BlueskyPicture[] | null
  /** The event's version when the form was opened; a save is refused if the event changed since. Left out for a new event. */
  version?: number
  /** The video of Bluesky's post, instead of pictures; null for none. */
  blueskyVideo?: BlueskyVideo | null
  /** The GIF of Bluesky's post, instead of pictures or a video; null for none. */
  blueskyGif?: BlueskyGif | null
  /**
   * Send to the Google calendar in Settings. Left out keeps what the event has; for a new event the
   * server ticks it when Google Calendar is set up and everyone may see the event.
   */
  publishToGoogle?: boolean | null
  /**
   * Put the event on the Twitch schedule of the channel in Settings. Left out keeps what the event has; for a new
   * event the server ticks it when Twitch is set up and everyone may see the event.
   */
  publishToTwitch?: boolean | null
  /** The event's colour on Google Calendar as Google's id; blank says the calendar's own. Left out keeps what the event has. */
  googleColour?: string
  /** Busy or free on Google Calendar. Left out keeps what the event has; a new event starts free. */
  googleShowAs?: GoogleShowAs
  /** Save although dates changed on their own cannot follow the series and are lost; sent after the 409 that named them. */
  agreedToDrop?: boolean
  /** Post each date on Bluesky. Left out keeps what the event has; a new event starts off. */
  publishToBluesky?: boolean
  /** How long before a date starts its Bluesky reminder goes: 0, 60, 1440, 4320 or 10080. */
  blueskyPostBeforeMinutes?: number
  /** Post each date on Bluesky as soon as it is live. Left out keeps what the event has; a new event starts on. */
  blueskyAnnounce?: boolean
  /** Who may reply: `['anyone']`, `['nobody']`, or any of `followers`, `following`, `mentioned`. */
  blueskyWhoCanReply?: string[]
  /** Quote posts of Bluesky's post are not allowed. */
  blueskyQuotesOff?: boolean
  /** The languages of Bluesky's post, up to 3 codes such as `en`; empty for none. */
  blueskyLanguages?: string[]
  /**
   * Each site's own title and description; blank says the shared one. Left out keeps what the event
   * has. VRChat's is plain text, Discord's takes `[words](https://address)` for a link, and
   * Google's turns that and bare web addresses into links.
   */
  vrChatTitle?: string
  vrChatDescription?: string
  discordTitle?: string
  discordDescription?: string
  googleTitle?: string
  googleDescription?: string
  /** Bluesky's is plain text and, with the title and the rest of the post, at most 300 characters. */
  blueskyTitle?: string
  blueskyDescription?: string
  /** The Modbot categories the event carries; an empty list takes them all off. */
  categoryIds: string[]
}

/** Who made a Discord server event. A person is never named. */
export type DiscordEventMaker = 'modbot' | 'bot' | 'person' | 'unknown'

/** One copy of a Discord server event that looks like a duplicate (calendar design §16). */
export type CalendarDiscordCopy = {
  id: string
  name: string
  startsAt: string
  started: boolean
  madeBy: DiscordEventMaker
  /** The bot's or app's name, for `modbot` and `bot`. */
  botName: string | null
  /** The Modbot calendar event this is the Discord event of, when it is one. */
  calendarEventId: string | null
  calendarEventTitle: string | null
}

export type CalendarDuplicate = { title: string; startsAt: string; copies: CalendarDiscordCopy[] }

/** Who made a copy: the bot's name, never a person's. */
export function madeByLabel(copy: Pick<CalendarDiscordCopy, 'madeBy' | 'botName'>): string {
  switch (copy.madeBy) {
    case 'modbot':
      return 'Modbot'
    case 'bot':
      return copy.botName ?? 'A bot'
    case 'person':
      return 'A person'
    default:
      return 'Unknown'
  }
}

export type CalendarDiscordDuplicates = {
  /** False when Discord's list could not be read: no server, bot not connected, or no answer. */
  read: boolean
  readAt: string | null
  duplicates: CalendarDuplicate[]
}

const base = '/api/calendar'

/** Where a person gets VRChat+, which VRChat's gallery upload needs on the account Modbot signs in as. */
export const VRCHAT_PLUS_URL = 'https://hello.vrchat.com/vrchatplus'

/** What the picture fields say while the account Modbot signs in as is known to have no VRChat+. The server's words for the same refusal. */
export const NEEDS_VRCHAT_PLUS = "Modbot's VRChat account needs VRChat+ to use pictures."

/**
 * Whether VRChat refused an upload for want of the permission to use the gallery tag (its words:
 * "You don't have permission to use tag: gallery."), which is what an account without VRChat+ gets.
 */
export function isGalleryRefusal(message: string): boolean {
  return /permission to use tag/i.test(message)
}

/** The largest VRChat calendar picture: 10 MB, the server's `VRChatPictureUploads.MaxBytes`. */
export const VRCHAT_PICTURE_MAX_BYTES = 10 * 1024 * 1024

/** The largest picture kept for Discord: 8 MB, the server's `CalendarCoverPicture.MaxBytes`. */
export const CALENDAR_COVER_MAX_BYTES = 8 * 1024 * 1024

/** Where a picture kept for Discord is read from (calendar design §15.4). */
export function coverAddress(coverId: string): string {
  return `${base}/covers/${encodeURIComponent(coverId)}`
}

/** Where a video kept for Bluesky's post is read from. */
export function blueskyVideoAddress(videoId: string): string {
  return `${base}/bluesky-video/${encodeURIComponent(videoId)}`
}

export const calendarApi = {
  view: (from: Date, to: Date) =>
    http.request<CalendarView>(
      `${base}?from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}`,
    ),
  event: (id: string) => http.request<CalendarEvent>(`${base}/events/${encodeURIComponent(id)}`),
  create: (body: CalendarEventInput) => http.post<CalendarEvent>(`${base}/events`, body),
  update: (id: string, body: CalendarEventInput) => http.put<CalendarEvent>(`${base}/events/${id}`, body),
  /** `postInChannel`: also post in the event's channel that it is cancelled, once. */
  cancel: (id: string, postInChannel = false) => http.post<void>(`${base}/events/${id}/cancel`, { postInChannel }),
  /**
   * Sends a failed place again, for a place with `canTryAgain`; with `plannedStartsAt`, the VRChat
   * change of that one date of a repeating event.
   */
  tryAgain: (id: string, place: CalendarPlaceName, plannedStartsAt?: string) =>
    http.post<void>(`${base}/events/${id}/${place}/try-again`, plannedStartsAt ? { plannedStartsAt } : {}),
  /** The form's input drawn the way each place would show it. Saves nothing. */
  preview: (eventId: string | null, input: CalendarEventInput, blueskyPost: BlueskyPostKind = 'reminder') =>
    http.post<CalendarPreview>(`${base}/preview`, { eventId, event: input, blueskyPost }),
  /** One date of a repeating event, with everything it says in `values`. 404: not a date of the repeat; 409: cancelled. */
  date: (id: string, plannedStartsAt: string) =>
    http.request<CalendarOccurrence>(`${base}/events/${encodeURIComponent(id)}/dates?plannedStartsAt=${encodeURIComponent(plannedStartsAt)}`),
  /** Moves one date of a repeating event, or gives it its own values; the other dates stay. */
  changeDate: (id: string, body: CalendarDateInput) => http.put<CalendarEvent>(`${base}/events/${id}/dates`, body),
  /** Cancels one date of a repeating event; the other dates stay. `postInChannel` as for `cancel`. */
  cancelDate: (id: string, plannedStartsAt: string, postInChannel = false) =>
    http.post<void>(`${base}/events/${id}/dates/cancel`, { plannedStartsAt, postInChannel }),
  /** Brings back one cancelled date of a repeating event, at the times it had. */
  bringBackDate: (id: string, plannedStartsAt: string) =>
    http.post<void>(`${base}/events/${id}/dates/bring-back`, { plannedStartsAt }),
  /** Opens the instance for the event's current or next time now. Answers with the event. */
  openNow: (id: string) => http.post<CalendarEvent>(`${base}/events/${id}/open`),
  remove: (id: string) => http.del<void>(`${base}/events/${id}`),
  /** Brings back an event that was just deleted. */
  restore: (id: string) => http.post<void>(`${base}/events/${id}/restore`),
  /**
   * Uploads a picture to VRChat for the event's VRChat calendar entry and answers with its file id,
   * to save as `vrChatImageId`. `eventId`: the event, when it is already saved.
   */
  uploadVRChatPicture: (picture: Blob, eventId: string | null) =>
    http.request<{ fileId: string }>(
      `${base}/vrchat-picture${eventId ? `?eventId=${encodeURIComponent(eventId)}` : ''}`,
      { method: 'POST', body: picture, headers: { 'content-type': picture.type || 'application/octet-stream' } },
    ),
  /**
   * The picture behind a picture link, fetched by Modbot so the form can crop it (calendar design
   * §15.2): a browser cannot read another site's picture, and VRChat's need Modbot's session.
   */
  pictureFromLink: async (url: string): Promise<Blob> => {
    let response: Response

    try {
      response = await fetch(`${base}/picture-link`, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ url }),
      })
    } catch {
      throw new ApiError(0, 'Could not reach the Modbot server. Is it still running?', null)
    }

    if (!response.ok) {
      let message = `The server answered ${response.status}.`
      try {
        const body: unknown = JSON.parse(await response.text())
        if (typeof body === 'object' && body !== null && 'error' in body) message = String((body as { error: unknown }).error)
      } catch {
        // Not JSON; the status is all there is to say.
      }
      throw new ApiError(response.status, message, null)
    }

    return response.blob()
  },
  /**
   * Keeps a picture cropped for Discord (calendar design §15.4) and answers with its id, to save as
   * `coverPictureId`: the Discord event's cover and the channel post's picture.
   */
  uploadCover: (picture: Blob) =>
    http.request<{ coverId: string }>(`${base}/cover`, {
      method: 'POST',
      body: picture,
      headers: { 'content-type': picture.type || 'application/octet-stream' },
    }),
  /**
   * Keeps a video for Bluesky's post and answers with its id, to save as `blueskyVideo.videoId`. Modbot keeps it
   * until the post is made, because Bluesky deletes an upload no post points to within hours.
   */
  uploadBlueskyVideo: (video: Blob) =>
    http.request<{ videoId: string }>(`${base}/bluesky-video`, {
      method: 'POST',
      body: video,
      headers: { 'content-type': video.type || 'application/octet-stream' },
    }),
  /** The Klipy key the GIF button searches with; null when none is set, and then the form has no GIF button. */
  gifKey: () => http.request<{ key: string | null }>(`${base}/gif-key`),
  /** Keeps the small JPEG copy of a cover that Bluesky is sent as the post's picture. */
  uploadCoverBlueskyCopy: (coverId: string, picture: Blob) =>
    http.request<void>(`${base}/cover/${encodeURIComponent(coverId)}/bluesky`, {
      method: 'PUT',
      body: picture,
      headers: { 'content-type': 'image/jpeg' },
    }),
  /** The ids of covers an event uses that Bluesky has no copy of and could not be sent as they are, leaving out `skip`. */
  coversNeedingBlueskyCopy: (skip: string[]) =>
    http.request<{ coverIds: string[] }>(
      `${base}/covers/needing-bluesky-copy${skip.length ? `?${skip.map((id) => `skip=${encodeURIComponent(id)}`).join('&')}` : ''}`,
    ),
  /** A kept cover's picture, as it was uploaded. */
  coverPicture: async (coverId: string): Promise<Blob> => {
    const response = await fetch(coverAddress(coverId))
    if (!response.ok) throw new ApiError(response.status, `The server answered ${response.status}.`, null)
    return response.blob()
  },
  inviteChoices: (forTemplate = false) =>
    http.request<CalendarInviteChoices>(`${base}/invite-choices${forTemplate ? '?template=true' : ''}`),
  feed: () => http.request<CalendarFeed>(`${base}/feed`),
  /** What the time of an event that started at `at` did. */
  results: (id: string, at: Date) =>
    http.request<CalendarResults>(
      `${base}/events/${encodeURIComponent(id)}/results?at=${encodeURIComponent(at.toISOString())}`,
    ),
  /** Every time an event ran over the last 90 days, the most at once first. */
  past: () => http.request<CalendarPast>(`${base}/past`),
  /** Discord server events, made by anyone, that look like copies of each other. Changes nothing. */
  discordDuplicates: () => http.request<CalendarDiscordDuplicates>(`${base}/discord-duplicates`),
  /**
   * Events with the same title starting at nearly the same time, among the stored events (including
   * those read from VRChat's group calendar), for the warning before a save. Changes nothing.
   */
  sameEvents: (title: string, startsAt: string, timeZone: string, eventId: string | null) =>
    http.post<CalendarSameEvents>(`${base}/same-events`, { title, startsAt, timeZone, eventId }),
  regenerateFeed: () => http.post<CalendarFeed>(`${base}/feed`),
  publicFeed: () => http.request<PublicCalendarFeed>(`${base}/public-feed`),
  setPublicFeed: (on: boolean) => http.put<PublicCalendarFeed>(`${base}/public-feed`, { on }),
  /**
   * Brings events made on VRChat, and changes and deletes made there, into Modbot's calendar
   * (calendar design §12). Asks VRChat only for months not read in the last five minutes, unless
   * `refresh`; can take several seconds.
   */
  readVRChat: (input: CalendarVRChatReadInput) =>
    http.post<CalendarVRChatRead>(
      `${base}/vrchat`,
      'upcoming' in input
        ? { upcoming: true, refresh: input.refresh ?? false }
        : { from: input.from.toISOString(), to: input.to.toISOString(), upcoming: false, refresh: input.refresh ?? false },
    ),
}

/** What a read of VRChat's calendar that did not go through says, or null when it did. */
export function vrchatReadProblem(read: CalendarVRChatRead): string | null {
  if (read.outcome === 'failed') return `Could not read VRChat's calendar${read.error ? `: ${read.error}` : '.'}`
  if (read.outcome === 'waiting') return "VRChat's calendar is waiting on its rate limit."
  return null
}

export const STATE_LABEL: Record<CalendarEventState, string> = {
  draft: 'Draft',
  scheduled: 'Scheduled',
  open: 'Open',
  finished: 'Finished',
  cancelled: 'Cancelled',
}

export const PLACE_LABEL: Record<CalendarPlaceName, string> = {
  vrchat: 'VRChat calendar',
  discordEvent: 'Discord event',
  channelPost: 'Channel post',
  cancelPost: 'Cancelled post',
  googleCalendar: 'Google Calendar',
  blueskyAnnouncement: 'Bluesky announcement',
  bluesky: 'Bluesky reminder',
  blueskyCancelled: 'Bluesky cancelled',
  twitchSchedule: 'Twitch schedule',
}

export const PLACE_STATE_LABEL: Record<CalendarPlaceState, string> = {
  waiting: 'Sending…',
  published: 'Published',
  failed: 'Failed',
  removed: 'Removed',
  skipped: 'Not sent',
}

/** The event's Bluesky lines: its announcement, its reminder and its cancelled post. */
export const isBlueskyLine = (place: CalendarPlaceName): boolean =>
  place === 'blueskyAnnouncement' || place === 'bluesky' || place === 'blueskyCancelled'

/**
 * A place's state in words: a Twitch schedule that waits is waiting for Twitch, not being sent, and a
 * Bluesky post that waits is waiting until the time it goes (`sendAt`, in the viewer's own clock).
 */
export function placeStateLabel(
  place: CalendarPlaceName,
  state: CalendarPlaceState,
  sendAt?: string | null,
  now: number = Date.now(),
): string {
  if (place === 'twitchSchedule' && state === 'waiting') return 'Waiting for Twitch'
  if (isBlueskyLine(place) && state === 'waiting' && sendAt && new Date(sendAt).getTime() > now)
    return `Waiting until ${dateTimeWithWeekday(sendAt)}`
  return PLACE_STATE_LABEL[state] ?? state
}

export const CATEGORY_LABEL: Record<string, string> = {
  arts: 'Arts',
  avatars: 'Avatars',
  dance: 'Dance',
  education: 'Education',
  exploration: 'Exploration',
  film_media: 'Film & media',
  gaming: 'Gaming',
  hangout: 'Hangout',
  music: 'Music',
  other: 'Other',
  performance: 'Performance',
  roleplaying: 'Roleplaying',
  wellness: 'Wellness',
}

export const PLATFORM_LABEL: Record<string, string> = {
  standalonewindows: 'PC',
  android: 'Android',
  ios: 'iOS',
}

export const DAYS: { value: string; label: string }[] = [
  { value: 'MO', label: 'Mon' },
  { value: 'TU', label: 'Tue' },
  { value: 'WE', label: 'Wed' },
  { value: 'TH', label: 'Thu' },
  { value: 'FR', label: 'Fri' },
  { value: 'SA', label: 'Sat' },
  { value: 'SU', label: 'Sun' },
]

/** "Every week", "Every 2 weeks": how often a repeating event falls. */
export function repeatEveryText(repeat: CalendarRepeat, every: number): string {
  const unit = { none: '', daily: 'day', weekly: 'week', monthly: 'month' }[repeat]
  return every > 1 ? `Every ${every} ${unit}s` : `Every ${unit}`
}

/** `2026-09-20T20:00` for a Date, in the browser's own time — what a datetime-local input holds. */
export function localInputValue(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`
}

/** An input for a new event: the next whole hour, two hours long, in the browser's time zone. */
export function blankEvent(now: Date): CalendarEventInput {
  const start = new Date(now)
  start.setMinutes(0, 0, 0)
  start.setHours(start.getHours() + 1)
  const end = new Date(start)
  end.setHours(end.getHours() + 2)

  return {
    title: '',
    description: '',
    startsAt: localInputValue(start),
    endsAt: localInputValue(end),
    timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC',
    repeat: 'none',
    repeatDays: [],
    repeatEvery: 1,
    repeatUntil: null,
    repeatTimes: null,
    worldId: null,
    accessType: 'members',
    region: 'us',
    imageUrl: null,
    vrChatImageId: null,
    category: 'other',
    languages: [],
    platforms: [],
    tags: [],
    visibility: 'group',
    notifyMembers: false,
    featured: false,
    publishToVRChat: true,
    publishToDiscord: true,
    postToChannel: false,
    channelId: null,
    autoOpen: false,
    openMinutesBefore: 10,
    draft: false,
    inviteHostUserId: null,
    inviteStaffUserIds: [],
    inviteListId: null,
    announceFirstJoinInDiscord: false,
    announceFirstJoinInVRChat: false,
    announceFirstJoinOnBluesky: false,
    mentionRoleId: null,
    postColour: null,
    coverPictureId: null,
    blueskyPictures: null,
    blueskyVideo: null,
    blueskyGif: null,
    vrChatTitle: '',
    vrChatDescription: '',
    discordTitle: '',
    discordDescription: '',
    googleTitle: '',
    googleDescription: '',
    googleColour: '',
    googleShowAs: 'free',
    publishToBluesky: false,
    blueskyPostBeforeMinutes: DEFAULT_BLUESKY_BEFORE,
    blueskyAnnounce: true,
    blueskyWhoCanReply: ['anyone'],
    blueskyQuotesOff: false,
    blueskyLanguages: [],
    blueskyTitle: '',
    blueskyDescription: '',
    categoryIds: [],
  }
}

/** An input for a new event at a time drawn on the calendar, in the browser's time zone. */
export function newEventAt(title: string, start: Date, end: Date): CalendarEventInput {
  return { ...blankEvent(start), title, startsAt: localInputValue(start), endsAt: localInputValue(end) }
}

/** What the server says when a save is refused because the event changed after the form opened (the same words as `CalendarEndpoints.ChangedSinceOpened`). */
export const CHANGED_SINCE_OPENED = 'This event was changed since you opened it.'

/** The input that edits an existing event. */
export function inputFrom(event: CalendarEvent): CalendarEventInput {
  return {
    title: event.title,
    description: event.description,
    startsAt: event.startsAtLocal,
    endsAt: event.endsAtLocal,
    timeZone: event.timeZone,
    repeat: event.repeat,
    repeatDays: event.repeatDays,
    repeatEvery: event.repeatEvery ?? 1,
    repeatUntil: event.repeatUntil,
    repeatTimes: event.repeatTimes ?? null,
    worldId: event.worldId,
    accessType: event.accessType,
    region: event.region,
    imageUrl: event.imageUrl,
    vrChatImageId: event.vrChatImageId,
    category: event.category,
    languages: event.languages,
    platforms: event.platforms,
    tags: event.tags,
    visibility: event.visibility,
    notifyMembers: event.notifyMembers,
    featured: event.featured ?? false,
    publishToVRChat: event.publishToVRChat,
    publishToDiscord: event.publishToDiscord,
    postToChannel: event.postToChannel,
    channelId: event.channelId,
    autoOpen: event.autoOpen,
    openMinutesBefore: event.openMinutesBefore,
    draft: event.state === 'draft',
    worldListId: event.worldListId ?? null,
    inviteHostUserId: event.inviteHostUserId ?? null,
    inviteStaffUserIds: event.inviteStaffUserIds ?? [],
    inviteListId: event.inviteListId ?? null,
    announceFirstJoinInDiscord: event.announceFirstJoinInDiscord ?? false,
    announceFirstJoinInVRChat: event.announceFirstJoinInVRChat ?? false,
    announceFirstJoinOnBluesky: event.announceFirstJoinOnBluesky ?? false,
    mentionRoleId: event.mentionRoleId ?? null,
    postColour: event.postColour ?? null,
    coverPictureId: event.coverPictureId ?? null,
    blueskyPictures: event.blueskyPictures ?? null,
    version: event.version,
    blueskyVideo: event.blueskyVideo ?? null,
    blueskyGif: event.blueskyGif ?? null,
    // Left out by an older server, and then left as the event has it.
    publishToGoogle: event.publishToGoogle ?? null,
    publishToTwitch: event.publishToTwitch ?? null,
    vrChatTitle: event.vrChatTitle ?? '',
    vrChatDescription: event.vrChatDescription ?? '',
    discordTitle: event.discordTitle ?? '',
    discordDescription: event.discordDescription ?? '',
    googleTitle: event.googleTitle ?? '',
    googleDescription: event.googleDescription ?? '',
    googleColour: event.googleColour ?? '',
    googleShowAs: event.googleShowAs ?? 'free',
    publishToBluesky: event.publishToBluesky ?? false,
    blueskyPostBeforeMinutes: event.blueskyPostBeforeMinutes ?? DEFAULT_BLUESKY_BEFORE,
    blueskyAnnounce: event.blueskyAnnounce ?? true,
    blueskyWhoCanReply: event.blueskyWhoCanReply ?? ['anyone'],
    blueskyQuotesOff: event.blueskyQuotesOff ?? false,
    blueskyLanguages: event.blueskyLanguages ?? [],
    blueskyTitle: event.blueskyTitle ?? '',
    blueskyDescription: event.blueskyDescription ?? '',
    categoryIds: (event.categories ?? []).map((c) => c.id),
  }
}
