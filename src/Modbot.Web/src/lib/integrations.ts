// Relative, with the extension, so the Node test runner loads it as it is (see lib/nav.ts).
import type { BlueskySettings, DiscordBotHealth, GoogleCalendarSettings, TwitchSettings } from './api.ts'
import { discordState, vrchatState, type State } from './status.ts'

/** The bot's one word, as the bot state read and the Health read both say it. */
export type DiscordBotState = DiscordBotHealth['state']

/**
 * The Integrations page (2026-09-30): one card for each outside service Modbot is connected to, its
 * status, and where in Settings it is set up. The setting up stays in Settings; the page only
 * gathers what was spread over four of its topics. A later integration is one more entry here.
 *
 * Plain data, so the tests can load it without a rendering library behind it, like lib/status.ts.
 */

/** A Settings topic, as `/settings#<topic>` names it (pages/Settings.tsx). */
export type SettingsTopic = 'vrchat' | 'discord' | 'integrations' | 'proxy' | 'google' | 'bluesky' | 'twitch'

/** The address that opens a Settings topic. */
export function settingsPath(topic: SettingsTopic): string {
  return `/settings#${topic}`
}

/**
 * One thing set up for an integration, by name. `topic` when it is set up somewhere other than the
 * card's own Set up, so its name can lead there.
 */
export type Part = { name: string; topic?: SettingsTopic }

export type IntegrationId = 'vrchat' | 'discord' | 'email' | 'google' | 'bluesky' | 'twitch'

export type Integration = {
  id: IntegrationId
  name: string
  parts: readonly Part[]
  /** Where Set up leads. */
  topic: SettingsTopic
  state: State
}

/** Not set up yet. Not a fault, so it is not coloured like one, as the sidebar's rows do. */
export const NEEDS_SETUP: State = { label: 'Needs setup', tone: 'muted' }

/** A part that has not answered, or that this person may not read. Never shown as working. */
const UNKNOWN: State = { label: 'Unknown', tone: 'muted' }

/** What the page reads to say each card's status. Null is not known (yet). */
export type IntegrationReading = {
  /** The VRChat gate's status, the one the sidebar's VRChat row reads. */
  gate: string | null
  /** Whether a Discord bot token is saved (the onboarding status). */
  discordConfigured: boolean
  /**
   * The bot's own state, from the bot state read (it needs Change settings, as the page does).
   * Undefined when that read was not made or has not answered; null when no bot runs.
   */
  discordBot: DiscordBotState | null | undefined
  /** Whether a mail server is saved (the onboarding status, which the Email sending card reads). */
  smtpConfigured: boolean
  /**
   * Settings → Google Calendar, from its own read (it needs Change settings, as the page does).
   * Undefined when that read was not made or has not answered.
   */
  googleCalendar: Pick<GoogleCalendarSettings, 'keyStored' | 'calendarId' | 'check' | 'sending'> | undefined
  /**
   * Settings → Bluesky, from its own read (it needs Change settings, as the page does). Undefined
   * when that read was not made or has not answered. Optional, so a reading made before Bluesky
   * came is still one.
   */
  bluesky?: Pick<BlueskySettings, 'handle' | 'appPasswordStored' | 'signedInWithBluesky' | 'check' | 'posting'> | undefined
  /**
   * Settings → Twitch, from its own read (it needs Change settings, as the page does). Undefined
   * when that read was not made or has not answered. Optional, so a reading made before Twitch
   * came is still one.
   */
  twitch?: Pick<TwitchSettings, 'clientId' | 'secretStored' | 'channel' | 'check' | 'live' | 'scheduleOn'> | undefined
}

/**
 * The integrations, in the order the sidebar puts VRChat and Discord, with Email, Google Calendar
 * and Bluesky after them.
 *
 * Each status in the sidebar's own words, starting with a capital as a label does, except that a
 * part that is not set up says "Needs setup" on every card alike.
 */
export function integrations(reading: IntegrationReading): Integration[] {
  return [
    {
      id: 'vrchat',
      name: 'VRChat',
      parts: [{ name: 'Account' }, { name: 'Group' }, { name: 'Proxy', topic: 'proxy' }],
      topic: 'vrchat',
      state: vrchatStatus(reading.gate),
    },
    {
      id: 'discord',
      name: 'Discord',
      parts: [{ name: 'Bot' }, { name: 'Server' }, { name: 'Channels' }, { name: 'Linking' }, { name: 'Roles' }],
      topic: 'discord',
      state: discordStatus(reading.discordConfigured, reading.discordBot),
    },
    {
      id: 'email',
      name: 'Email',
      parts: [{ name: 'Mail server' }, { name: 'Alerts' }],
      topic: 'integrations',
      state: reading.smtpConfigured ? { label: 'Working', tone: 'ok' } : NEEDS_SETUP,
    },
    {
      id: 'google',
      name: 'Google Calendar',
      parts: [{ name: 'Key' }, { name: 'Calendar' }, { name: 'Sync' }],
      topic: 'google',
      state: googleStatus(reading.googleCalendar),
    },
    {
      id: 'bluesky',
      name: 'Bluesky',
      parts: [{ name: 'Account' }, { name: 'Posting' }],
      topic: 'bluesky',
      state: blueskyStatus(reading.bluesky),
    },
    {
      id: 'twitch',
      name: 'Twitch',
      parts: [{ name: 'App' }, { name: 'Channel' }, { name: 'Live' }, { name: 'Post' }],
      topic: 'twitch',
      state: twitchStatus(reading.twitch),
    },
  ]
}

/**
 * Needs setup until a client id, a secret and a channel are saved and Check has run on them; then
 * Failed when Check found a problem (a refused secret, a channel Twitch does not have), Set up while
 * the live poll and Keep Twitch schedule updated are off, and Live while either is on.
 */
function twitchStatus(twitch: IntegrationReading['twitch']): State {
  if (twitch === undefined) return UNKNOWN
  if (!twitch.clientId || !twitch.secretStored || !twitch.channel || !twitch.check) return NEEDS_SETUP
  if (twitch.check.problem) return { label: 'Failed', tone: 'bad' }
  if (!twitch.live && !twitch.scheduleOn) return { label: 'Set up', tone: 'muted' }
  return { label: 'Live', tone: 'ok' }
}

/**
 * Needs setup until a handle and a way to sign in (an app password, or a sign-in with Bluesky) are
 * saved and Check has run on them; then Failed
 * when Check, or a sign-in since, found a problem (a refused app password, a handle that leads
 * nowhere), Off while Posting is off, and Working while posts go to Bluesky.
 */
function blueskyStatus(bluesky: IntegrationReading['bluesky']): State {
  if (bluesky === undefined) return UNKNOWN
  if (!bluesky.handle || !(bluesky.appPasswordStored || bluesky.signedInWithBluesky) || !bluesky.check) return NEEDS_SETUP
  if (bluesky.check.problem) return { label: 'Failed', tone: 'bad' }
  if (!bluesky.posting) return { label: 'Off', tone: 'muted' }
  return { label: 'Working', tone: 'ok' }
}

/**
 * Needs setup until a key and a calendar are saved and Check has run on them; then Failed when
 * Check, or the sending since, found a problem (a refused key, a calendar Modbot cannot change),
 * Off while Keep Google updated is off, and Working when events are being sent.
 */
function googleStatus(google: IntegrationReading['googleCalendar']): State {
  if (google === undefined) return UNKNOWN
  if (!google.keyStored || !google.calendarId || !google.check) return NEEDS_SETUP
  if (google.check.problem) return { label: 'Failed', tone: 'bad' }
  if (!google.sending) return { label: 'Off', tone: 'muted' }
  return { label: 'Working', tone: 'ok' }
}

function vrchatStatus(gate: string | null): State {
  if (gate === null) return UNKNOWN
  if (gate === 'NotConfigured') return NEEDS_SETUP
  return capitalised(vrchatState(gate))
}

function discordStatus(configured: boolean, bot: DiscordBotState | null | undefined): State {
  if (!configured) return NEEDS_SETUP
  if (bot === undefined) return UNKNOWN
  if (bot === null || bot === 'NotConfigured') return NEEDS_SETUP
  return capitalised(discordState(bot))
}

function capitalised(state: State): State {
  return { ...state, label: state.label.charAt(0).toUpperCase() + state.label.slice(1) }
}
