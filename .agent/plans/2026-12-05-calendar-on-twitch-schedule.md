# Plan: calendar events on the Twitch schedule (issue #16)

- **Date:** 2026-12-05
- **Status:** Plan only. No code written. Nothing tried against real Twitch.
- **Issue:** https://github.com/Modbot/Modbot/issues/16 ("Events publish to Discord, VRChat, Google and Bluesky but
  not to the linked Twitch channel's Schedule. Wanted: a publish-to switch for Twitch that creates, updates and
  cancels schedule entries. Needs a plan: Twitch's schedule API limits and permissions, repeating events, and the
  fact that real Twitch has not been tried yet.")
- **Reads with:** `.agent/specs/2026-10-07-twitch-design.md` (the Twitch spec; step 4 there is this work),
  `.agent/specs/2026-09-15-modbot-calendar-design.md`, the Google Calendar design.

## 1. Goal

A calendar event gets a **Twitch schedule** switch in the form, next to Google Calendar and Bluesky. Ticked, Modbot
puts the event on the linked channel's Schedule tab, keeps it in line when the event is edited or moved, marks it
cancelled when it is cancelled, and takes it off when it is deleted or over. If Twitch refuses, the event says so in
plain words, like the other places do.

## 2. What exists today

**Twitch is read-only and has no sign-in.** The whole Twitch feature uses an **app token** (client credentials) made
from the Twitch app's client id and secret, to read Get Users and Get Streams.

- App token only: `src/Modbot.Core/Twitch/TwitchSignIn.cs:19-70` (client credentials, kept in memory, no refresh
  token, one request a minute). The class even says "nobody signs in".
- Client: `src/Modbot.Core/Twitch/TwitchClient.cs:55-64` (`https://api.twitch.tv/helix/`,
  `https://id.twitch.tv/oauth2/token`); calls are `TokenAsync` (:70), `ChannelAsync` (:109), `StreamAsync` (:136). No
  call writes to Twitch.
- Settings columns: `src/Modbot.Core/Data/Entities/Settings.cs:343-409` (`TwitchClientId`, encrypted secret,
  `TwitchChannelLogin`, `TwitchChannelId`, `TwitchCheckedAt`, `TwitchProblem`, `TwitchStoppedUntil` (the 429 stop),
  `TwitchLiveOn`, the live-post template and places). No user token, no scope.
- Errors and the cold stop: `src/Modbot.Core/Twitch/TwitchErrors.cs:8-26` (`TwitchProblem`: `CredentialsRefused`,
  `Unauthorized`, `Limited`, `Unavailable`, `Other`), stops at :66-72 (15 min, least 1 min, most 24 h), `StopUntil`
  :125, `Sentence` :143.
- Settings endpoints and Check: `src/Modbot.Api/Features/Settings/TwitchSettingsEndpoints.cs` (GET/PUT/DELETE
  :112-267, `POST /check` :312). The page: `src/Modbot.Web/src/components/settings/twitch/TwitchSection.tsx`.
- The user doc tells people to enter `http://localhost` as the Twitch app's redirect URL because "Modbot never signs
  in": `docs/content/docs/integrations/twitch.mdx:11-12,29`. **An already-linked channel therefore has a redirect URL
  that cannot work for a sign-in.**
- The Twitch spec lists the schedule as not built because "the channel is not an Affiliate":
  `.agent/specs/2026-10-07-twitch-design.md:6-7,193-195`. `docs/content/docs/not-built-yet.mdx:61-66` repeats it.
- Calendar to Twitch today is only the other direction: streams linked to the event on at the time
  (`CalendarEndpoints.cs:2589-2598,2754-2756`, `CalendarContracts.cs:473,496-499`).

**How a calendar publish target is built (Google is the model):**

- Switch on the event: `CalendarEvent.PublishToGoogle` (`src/Modbot.Core/Data/Entities/CalendarEvent.cs:330`),
  `PublishToBluesky` (:348). The five where-it-goes switches are the series' own; a date cannot differ in them, "a date
  that should not go somewhere is cancelled instead" (`src/Modbot.Core/Calendar/CalendarDateOwnValues.cs:26-34`).
- Rules in Core: `CalendarGoogle.SetUp/Ready/MembersOnly/WantsOf` (`src/Modbot.Core/Calendar/CalendarGoogle.cs:54-107`):
  members-only events never go; cancelled events stay marked for a day (`KeepCancelledFor` :42).
- The body and its store marker: `CalendarGoogleBody.For` (`src/Modbot.Core/Calendar/CalendarGoogleBody.cs:61-103`),
  `Fingerprint` :110, one date of a series `DateFor` :202-246.
- The loop: `CalendarGooglePublisher.RunOnceAsync` (`src/Modbot.Api/Features/Calendar/CalendarGooglePublisher.cs:170-274`):
  one pass every 20 s from `CalendarGoogleService.cs:16-65`, a place row per event
  (`CalendarEventPlace`, `CalendarEvent.cs:637-713`), writes only when the marker changes, edits settle for 20 s
  (`SettleFor` :75), at most 10 calls a pass (:84), cold stop on a limit (:51-56), "at most once" with a read-back
  before a second insert (:43-49), a "remove everything" mode (`GoogleRemovingEvents`, `Settings.cs:341`).
- A series on Google is one recurring event with `RRULE` and `EXDATE` (`CalendarGoogleBody.cs:79-87`); a date changed
  on its own is a separate write (`DateFor`, publisher :774-789). Dates: `CalendarRepeat.Between/PlannedBetween`
  (`src/Modbot.Core/Calendar/CalendarRepeat.cs:88,169`), `CalendarDates.IsPlain/CanForget`
  (`src/Modbot.Core/Calendar/CalendarDates.cs:128-155`).
- Date's own values (migration `20261206032703_CalendarDateOwnValues`): `CalendarDateChange.OwnValues`
  (`CalendarEvent.cs:482`), `CalendarDateValues.EventOn` lays a date's values over the series. Each site has its own
  title and description fields (`CalendarEvent.cs:65-92`).
- Ready check and "Not set up": `src/Modbot.Api/Features/Calendar/CalendarReadiness.cs:30-93`; Health
  `src/Modbot.Api/Features/Health/SyncHealthEndpoints.cs:385-465`; form chip `src/Modbot.Web/src/lib/calendarPlaces.ts:100-152`;
  templates carry the switch too (`CalendarTemplateContracts.cs`, `calendarTemplates.ts`).
- Sign-in with a redirect already exists for Bluesky: callback at `/api/bluesky/callback`, built from the Settings
  public address (`src/Modbot.Core/Bluesky/BlueskyOAuth.cs:144-147,254-257`, `BlueskyOAuthEndpoints.cs:51-141`). It is
  the model for a Twitch sign-in.

## 3. What Twitch allows (read from dev.twitch.tv on 2026-12-05)

Sources:
- Schedule reference: https://dev.twitch.tv/docs/api/reference/schedule
- Sign-in (authorization code): https://dev.twitch.tv/docs/authentication/getting-tokens-oauth/
- Refreshing: https://dev.twitch.tv/docs/authentication/refresh-tokens/
- Rate limits: https://dev.twitch.tv/docs/api/guide/#twitch-rate-limits
- Search Categories: https://dev.twitch.tv/docs/api/reference/search

| Fact | Source |
|---|---|
| Create: `POST /helix/schedule/segment`. Needs a **user access token with `channel:manage:schedule`**; `broadcaster_id` "must match the token's user ID" (the channel's owner signs in, not a moderator). | schedule ref |
| Body: `start_time` (RFC 3339, cannot be in the past), `timezone` (IANA), `duration` **30 to 1380 minutes**, optional `is_recurring` (weekly), `category_id`, `title` (**max 140 characters**). | schedule ref |
| 403 on create: "Only partners and affiliates may add **non-recurring** broadcast segments." So a channel that is neither can add **recurring (weekly) entries only**. | schedule ref |
| 400 on create: past or bad start, bad timezone or duration or category, title too long or **failed AutoMod**, **overlapping entry**, full schedule. Max **365 entries** a schedule. | schedule ref |
| Update: `PATCH /helix/schedule/segment?broadcaster_id&id`. Body fields all optional: `start_time` (only partners/affiliates, only non-recurring), `duration`, `category_id` ("" removes it), `title`, `timezone`, `is_canceled`. On a recurring entry, title/category/duration/timezone change **the whole series**. | schedule ref |
| **Cancelling a recurring entry cancels "the first segment after the current UTC time", not necessarily the one named** (unless it is that one). No way to cancel a chosen later week. | schedule ref |
| Delete: `DELETE /helix/schedule/segment`, 204. **Deleting a recurring entry removes every segment of the series.** Cancel keeps the entry (it reads back as `canceled_until`); delete removes it. | schedule ref |
| Read: `GET /helix/schedule` works with an app or user token. Fields: `id`, `start_time`, `end_time`, `title`, `canceled_until`, `category`, `is_recurring`; up to 100 `id`s; 25 a page. Entries have **no description and no custom id or hidden property.** | schedule ref |
| Vacation (`PATCH /helix/schedule/settings`) is a separate switch; Modbot does not use it. | schedule ref |
| User sign-in: `https://id.twitch.tv/oauth2/authorize` (`client_id`, `redirect_uri`, `response_type=code`, `scope`, `state`), then token exchange at `https://id.twitch.tv/oauth2/token` with the secret. The redirect URL must be one registered on the Twitch app. | getting-tokens |
| Refresh: a **confidential** client's refresh token does not expire, but each refresh returns a **new refresh token that must be stored**; a **public** client's expires after 30 days. Password change or disconnect makes the refresh fail with 401: sign in again. | refresh-tokens |
| Rate limits: a token bucket **per client id per user** for user tokens, 1 point a request unless an endpoint says otherwise, 429 on empty, `Ratelimit-Reset` says when. **The schedule endpoints state no size or cost of their own.** | guide |
| Search Categories: `GET /helix/search/categories?query=`, app or user token, `first` up to 100; gives `id`, `name`. | search ref |

**Not confirmed from the docs, to be checked on a real channel (or in step 1 against the Get Users page):**
whether Get Users says if the channel is an Affiliate/Partner (`broadcaster_type`); that a non-Affiliate can in
practice create a weekly entry; how a weekly entry follows daylight-saving changes; what Twitch's "overlap" check
counts; the schedule endpoints' own rate cost; the token-validation address. The Twitch help centre page I tried
(help.twitch.tv schedule article) returned 404, so the Twitch-side rules for non-Affiliates are only as strong as the
API reference's 403 line.

## 4. Design

### 4.1 Plain names

UI and code: **Twitch schedule** (the place and the switch), **entry** for one schedule item (Twitch's own word,
"segment", stays out of the UI and out of our identifiers), **Sign in to Twitch**, **Keep Twitch schedule updated**,
**weekly entry** (repeats by itself on Twitch) and **single entry** (one date). Place word `twitchSchedule`. No
explanatory paragraphs in the UI (CLAUDE.md "controls, not explanations").

### 4.2 Sign-in and what an already-linked channel must do

Twitch needs a user token, so **this feature adds the first Twitch sign-in**.

1. Scope: only `channel:manage:schedule`. Nothing else is asked.
2. The channel's owner presses **Sign in to Twitch** in Settings → Twitch. Modbot sends them to Twitch's authorize
   page (random `state` kept server-side, callback `/api/twitch/callback` on the public address, like Bluesky's), takes
   the code, exchanges it with the stored client secret, and keeps the access token, the refresh token, the scope and
   the signed-in login, **encrypted** with `ISecretProtector` (same as the secret). Nothing is shown in chat or the UI.
3. It is refused unless the signed-in user's id equals `TwitchChannelId` (Twitch also refuses a mismatched
   `broadcaster_id`).
4. Tokens: refresh when under five minutes are left or after a 401, **write the new refresh token before using the new
   access token**, one refresh at a time (a lock, like `TwitchSignIn`'s gate). A refresh that fails with 401 stores
   the problem "Sign in to Twitch again." and stops the lane until the owner signs in. A signed-in token that lacks the
   scope is the same problem.
5. **An already-linked channel must do two things, once:** (a) in the Twitch developer console add Modbot's callback
   address to the app's **OAuth Redirect URLs** (the doc's `http://localhost` stays harmless but cannot be used);
   (b) press **Sign in to Twitch**. The client id and secret are not re-entered. The Twitch app must be a
   **Confidential** client (it has a secret; confidential tokens do not expire after 30 days). Settings shows the
   exact callback address to copy (a value, not an explanation). Without a public address in Settings, the button is
   disabled with the reason as the control's label, like Bluesky's.
6. **Forget** (existing) also forgets the user token. A new **Sign out** forgets only the user token and switches the
   schedule off. Check (existing) also proves the user token still works when one is stored (one cheap Get Schedule).

### 4.3 The switch, readiness and what goes

- Event: new `PublishToTwitch` (bool). Settings: `TwitchScheduleOn` (**Keep Twitch schedule updated**) and
  `TwitchScheduleRemoving` (**Delete Modbot's entries from Twitch**), mirroring Google's pair
  (`Settings.cs:334,341`).
- **Set up** = client id, secret, channel checked (`TwitchCheckedAt`, no `TwitchProblem`), a user token with the scope
  that belongs to the channel, no refresh problem. **Ready** = set up and `TwitchScheduleOn`. Shown in
  `CalendarReadiness`, Health and the form chip exactly as Google's ("Not set up").
- Members-only events never go (same rule as Google, `CalendarGoogle.cs:71-83`): the schedule is public.
- Ticks by default like Google (`TicksByDefault`, `CalendarGoogle.cs:89`) when set up and not members-only: see open
  question 3.
- Whole-event states, like `CalendarGoogle.WantsOf`: scheduled/open = there; finished = kept only (nothing new is made);
  cancelled = see 4.6; draft/deleted = nothing.

### 4.4 Mapping an event to entries

| Modbot | Twitch |
|---|---|
| Title | `title`, the Twitch-specific title if the event has one is **not** added now (no per-site title fields for Twitch in step 1; see Decided), else the shared title, cut at 140 characters with an ellipsis. AutoMod refusal shows as a failure. |
| Description, picture, world, links | Not sent. Twitch entries have none. |
| Start | `start_time` of the date (UTC, RFC 3339), `timezone` = the event's IANA zone (`CalendarEvent.TimeZone`, `CalendarEvent.cs:185`). |
| Length | `duration` in minutes: the date's own length, **at least 30, at most 1380**. |
| Category | The one chosen in Settings → Twitch (**Category**, searched by name with Search Categories; none = no category). |
| Visibility | Members-only events never go. |

Two kinds of entry, chosen per event by the rules below:

**Weekly entry** (Twitch repeats it by itself). Used when the event repeats **weekly, every 1 week**, with any
selection of days. One weekly entry per selected day (Twitch's weekly entry is one slot). Why: it is the only thing a
non-Affiliate channel may create at all, and it avoids filling the 365 limit. An event with an end (`RepeatUntil` or
`RepeatTimes`) keeps its entries until the last date has ended, then they are deleted (Twitch has no end date).

**Single entries** (one per date). Used for everything else: not repeating, daily, monthly, every other week or more,
and any weekly event whose dates changed on their own in a way a weekly entry cannot show (4.5). Only dates starting in
the next **28 days** exist on Twitch; each pass adds the next ones and removes entries for dates no longer wanted.
Twitch only allows these for **Affiliate or Partner** channels; if Modbot knows the channel is neither (step 1 reads it),
the event shows "Twitch only takes single entries from Affiliates and Partners." and sends nothing; if it does not
know, Twitch's 403 is shown the same way and not retried.

A start time already in the past is never sent (Twitch refuses it); a date that started is simply left as it is.

### 4.5 Repeating events, dates changed on their own (the hard part)

Google can express one changed date as a separate write because it has an instance per date. **Twitch cannot for
weekly entries**: `start_time` cannot change on a recurring entry, and a cancel hits only the next occurrence
(section 3). So for a weekly entry:

| Change to one date | What Modbot does |
|---|---|
| Series title, length, time zone changed | Update the weekly entry (applies to every week). |
| Series start time or days changed | Delete the weekly entry and make a new one (Twitch cannot move it). Twitch deletes the whole series anyway. |
| One date **cancelled** | Cancel it **when it is the next one** on Twitch: the pass cancels it as soon as no earlier date is left to run, which is the case Twitch's rule supports. Until then the date shows "Waiting for Twitch" and not a failure. If the date passes before that, nothing was needed. A cancelled date that is not the next one is never named to Twitch. |
| One date **moved or given its own words** (a date's own values) | A weekly entry cannot show it. Channel can make single entries: make a single entry for the new time, and cancel that week's weekly occurrence by the rule above. Channel cannot: the date shows "Twitch can't change one date of a weekly entry." (held, not retried) and Twitch keeps the series' time. |
| Date's own words differ only in text | Nothing: Twitch shows only the title; a date's own **title** is not sent for weekly entries. |

For single entries a date change is a normal update/cancel/create of that date's entry, found by the date's planned
start (as `CalendarDateChange.PlannedStartsAt` names a date, `CalendarEvent.cs:454-461`). The date's own times and
title win over the series' (`CalendarRepeat.Between` applies them already).

### 4.6 Edits, cancels, deletes

- **Edit:** a store marker (the hash of title, start, duration, zone, category, kind) per entry; written only when it
  changes, after the event has gone 20 s without an edit (`SettleFor`).
- **One date or the whole event cancelled (single entries):** `PATCH is_canceled=true`, kept a day after the date
  ends, then deleted (Google's `KeepCancelledFor`, `CalendarGoogle.cs:42`).
- **Whole event cancelled or deleted, weekly entries:** delete at once (Twitch cannot mark a whole series
  cancelled; cancel affects only the next date).
- **Event no longer wanted** (untick, members-only, draft): delete its entries.
- **Delete Modbot's entries from Twitch:** the removing mode.
- **Entries are Modbot's own by record only.** Twitch gives no custom id or hidden field, so a create with no answer
  cannot be read back by id as Google's is. Read-back instead matches the schedule by `start_time` + title + duration
  and adopts only an exact match no other Modbot entry already holds; with no match it creates again at the next
  pass after one minute. Modbot **never deletes or edits an entry it has no id for.**

### 4.7 Data

Migration (name in plain words, e.g. `PutEventsOnTheTwitchSchedule`):

- `settings`: `twitch_user_token_encrypted`, `twitch_refresh_token_encrypted`, `twitch_token_expires_at`,
  `twitch_signed_in_login`, `twitch_schedule_on`, `twitch_schedule_removing`, `twitch_schedule_category_id`,
  `twitch_schedule_category_name`, `twitch_channel_kind` (affiliate, partner, none, unknown), `twitch_schedule_problem`.
- `calendar_event`: `publish_to_twitch` (false), also on `calendar_template` as the other switches are.
- New table `calendar_twitch_entry` (an event has many entries, so not a `calendar_event_place` row): `event_id`,
  `planned_starts_at` (the date's key, or the day slot for a weekly entry), `kind` (single/weekly), `twitch_id`,
  `state`, `sent_marker`, `failed_marker`, `error`, `error_at`, `updated_at`, `removed_at`.
- `calendar_event_place` gets one summary row per event with place `twitchSchedule` (state Published/Failed/Waiting)
  so Open, Health and the details screen reuse the existing display.
- Check also writes the kind it learned (if Get Users says so, section 3).

### 4.8 Limits and failures

- **Never retry a 429**: stop every Twitch call until `TwitchStoppedUntil` (`TwitchErrors.StopUntil`, :125); the next
  pass makes one probe call (as Google's lane does).
- Schedule rate limit: the docs give no schedule-specific cost. **NOT MEASURED** in the code (per the repo rule on
  unknown endpoint limits): a cautious placeholder of **one write every 2 seconds, at most 10 calls a pass, a pass every
  20 seconds**, marked NOT MEASURED where the limit is set; the Twitch guide's per-user bucket is the real cap.
- Failures shown on the event in Twitch's words made plain (`TwitchErrors.Sentence` style): "Twitch only takes single
  entries from Affiliates and Partners.", "Twitch refused the title.", "This overlaps another entry on your schedule.",
  "Your schedule is full (365 entries).", "Sign in to Twitch again.", "Twitch is limiting Modbot; trying again at
  <time>.", "Twitch can't change one date of a weekly entry." Held failures are not retried until the event changes
  (failed marker, as Google's).
- Health shows the lane: set up / limited / signed out / failed count, like Google's (`SyncHealthEndpoints.cs:385-465`).
- Audit/fact rows follow Google's (`RecordFactsAsync`): one fact when an entry is made, changed, cancelled, removed.

## 5. Decided (do not ask the owner)

1. Own place and own table (`calendar_twitch_entry`), own 20-second loop `CalendarTwitchService`, own publisher class,
   separate from Google's, so a Twitch limit stops nothing else.
2. Scope is only `channel:manage:schedule`; sign-in is by the channel owner, matched to `TwitchChannelId`.
3. Tokens encrypted with `ISecretProtector`, never shown, refresh token stored before the new access token is used.
4. Title only (cut at 140), no description, no picture, no link. No Twitch-specific title field now (the shared title is
   used); add one later only if asked.
5. Weekly entries for plain weekly-every-week events, single entries (28 days ahead) for everything else.
6. Members-only events never go. Finished events are left alone; cancelled single entries are cancelled then deleted a day
   after; cancelled weekly entries are deleted at once.
7. 429 is never retried; the lane waits out `TwitchStoppedUntil`.
8. Over 23 hours is cut to 1380 minutes.
9. A category is a Settings value, not an event field.
10. Single entries need an Affiliate/Partner channel; the plan does not hide that, it says it in the failure.
11. Tests are written, not run, by builders (CLAUDE.md "Tests and CI come at the end"). Push to `staging`.
12. Everything that leaves the server for Twitch is public on the Schedule tab: title, start, length, time zone,
    category. Privacy and the Twitch page say so.

## 6. Steps (one builder run each)

Order matters: 1 and 2 can run in parallel; 3 needs 2; 4 needs 1 to 3; 5 needs 4; 6 last.

**Step 1: Sign in to Twitch (user token).** Settings columns for the tokens, `TwitchUserSignIn` (authorize link, state,
callback `/api/twitch/callback`, code exchange, refresh with a lock, rotated refresh token stored first), endpoints
`POST /api/settings/twitch/sign-in` (returns the address), the callback, `DELETE .../sign-in` (Sign out), Check also
tests the user token and reads the channel kind (confirm Get Users field first), `FakeTwitch` learns the token calls,
Settings → Twitch gets **Sign in to Twitch** / **Sign out** and the callback address to copy.
Acceptance: unit tests for state mismatch, wrong user, refresh rotation, 401 refresh; `dotnet build -c Release`, web
typecheck/lint/build, `has-pending-model-changes` clean. **Needs a real Twitch channel and app:** the whole sign-in round
trip (redirect URL registered, scope shown on Twitch's consent page, owner returns signed in, a refresh after the access
token ends).

**Step 2: The rules (Core, pure code).** `CalendarTwitch` (SetUp, Ready, MembersOnly reuse, WantsOf), `CalendarTwitchBody`
(title cut, duration clamp 30 to 1380, start and zone, marker), entry planner: which dates in the next 28 days, weekly vs
single choice, weekly entry per selected day, end-of-series deletion, "next date" test for a cancelled weekly date, the
table in 4.5 as one function. Acceptance: Core tests for every row of 4.4 and 4.5 (non-repeating, weekly one day, weekly
two days, every-other-week, daily, monthly, until and times, a cancelled date, a moved date, DST, a 20-minute event, a
25-hour event, a past start). No Twitch needed.

**Step 3: Twitch client for the schedule.** In `TwitchClient`: create, update (incl. cancel), delete, get schedule by
ids and by window, search categories; user-token variants of the 401 handling; failure sorting into plain problems;
`FakeTwitch` supports them with Twitch's documented refusals (403 non-recurring, 400 overlap, 400 AutoMod, 404, 429 with
`Ratelimit-Reset`). Acceptance: client tests against the fake including 429 never repeated. **Needs a real channel** for
the unconfirmed behaviours in section 3 (record them in `.agent/research/` as fixtures).

**Step 4: Data and switch plumbing.** Migration (4.7), `PublishToTwitch` through the event contracts, create/update
endpoints, templates, the fields list that copies an event (`CalendarEventFields`), readiness
(`CalendarReadiness`), Health, settings endpoint fields for **Keep Twitch schedule updated**, the category search, and
**Delete Modbot's entries from Twitch**. Acceptance: build, `has-pending-model-changes`, endpoint tests written. No
Twitch needed.

**Step 5: The publisher and its loop.** `CalendarTwitchPublisher` (modelled on `CalendarGooglePublisher`) and
`CalendarTwitchService`: pass every 20 s, settle, call budget, cold stop, create/update/cancel/delete, the weekly and
single paths, held failures, read-back after a create with no answer, removing mode, facts. Acceptance: publisher tests
with `FakeTwitch` for each row of 4.4 to 4.6. **Needs a real channel** to confirm: a weekly entry made by a non-Affiliate,
the cancel-the-next-date rule, a delete of a weekly entry, overlap behaviour, entries showing on the live Schedule tab.

**Step 6: The web.** Form chip **Twitch schedule** (set up / not set up / members only, like Google's,
`calendarPlaces.ts`), the event details state and failure line, the calendar template switch, Health row, the integrations
card's status line. No explanatory text; names only. Acceptance: web typecheck, lint, build, unit tests for the chip;
**check in a browser against the localhost stack** (`http://localhost:8080`, test sign-in per CLAUDE.md) with the fake
Twitch: tick, edit, cancel, untick. Real Twitch needed only for step 7.

**Step 7: Docs.** See section 8. Acceptance: docs site build.

**Step 8 (owner, with a builder watching): real Twitch try-out.** Add the redirect URL, sign in, make a weekly test
event, check it on the channel's Schedule tab, edit its title and length, cancel the next date, cancel the event, delete
it. If the channel is ever an Affiliate: the same for a single entry. Writes the findings to `.agent/research/` and
updates section 3's "not confirmed" list. This is the only check that proves it works the way the owner will see it.

## 7. Risks

- **The owner's channel is not an Affiliate** (Twitch spec :6-7). Only weekly entries can be tried today; the single
  entry path is built from the docs alone and untested until the channel qualifies. Weekly entries by a non-Affiliate are
  documented as allowed only by implication (the 403 names non-recurring ones).
- **A cancel on a recurring entry hits "the first segment after now."** Cancelling a later week cannot be done;
  Modbot waits until it is the next date. If Twitch's real behaviour differs, Modbot could cancel the wrong week on a
  public schedule. Mitigation: read the schedule back after every cancel and compare `canceled_until`; stop and show a
  failure on a mismatch.
- **No ids or hidden properties**: ownership of an entry after a create with no answer rests on matching time and title.
  A viewer-facing duplicate is possible if the match fails. Mitigation: one-minute wait, exact match, never delete what
  Modbot has no id for.
- **Twitch's refresh token rotates**; a crash between "refresh answered" and "stored" loses sign-in (the owner signs in
  again). Mitigation: store before use, one refresher at a time.
- **Redirect URL and public address**: an owner who has no public address cannot sign in (Bluesky has the same rule).
- **A 365-entry cap and an overlap check** can reject sends; both are shown, not hidden.
- **DST on weekly entries** is unconfirmed; the owner may see an hour off after a change until Modbot re-sends.
- **Public schedule**: a wrong or sensitive title is public at once. Title comes from the event; AutoMod may refuse.
- **App token vs user token mix-up**: Get Schedule accepts both, writes only a user token; the code must not fall back to
  the app token on a write.
- Rate cost of the schedule endpoints is unknown (placeholder, NOT MEASURED).
- The Twitch Developer Services Agreement (open in the Twitch spec §12) is still unchecked and now matters more,
  because Modbot holds a user token.

## 8. Docs to update (CLAUDE.md: every feature gets a page)

- `docs/content/docs/integrations/twitch.mdx`: new section for **Sign in to Twitch**, the redirect URL to add for a
  channel already linked (replace the "nobody signs in to Twitch" line at :11-12 and the `http://localhost` step at
  :29), **Sign out**, **Keep Twitch schedule updated**, **Category**, the table of what leaves the server (add
  `id.twitch.tv` user token and `api.twitch.tv` schedule writes), and the Affiliate/Partner note as a table row, not prose.
  Remove the line at :169 about the schedule.
- New page `docs/content/docs/moderation/twitch-schedule.mdx` (what goes, what does not, weekly vs single entries, repeat
  rules, what a failure says), listed in `docs/content/docs/moderation/` overview and in `calendar.mdx` (the tables of
  places near lines 367-411 and the readiness list near :382).
- `docs/content/docs/integrations/index.mdx` and the Introduction (`docs/content/docs/index.mdx`) paragraph for the
  calendar: add Twitch to the list of places.
- `docs/content/docs/not-built-yet.mdx:61-66`: take "Putting events on the channel's Twitch schedule" off; keep the
  webhooks line.
- `docs/content/docs/privacy.mdx` and `security.mdx` (stored Twitch tokens, what Twitch gets).
- The Twitch spec `.agent/specs/2026-10-07-twitch-design.md`: new section for the schedule (decisions in section 5
  here), and §12 updated. `PRIVACY_POLICY.md` is the developer's file: mention to the owner, leave alone (spec §12).
- Link previews: no new page in the moderator app; the docs page uses the docs site's metadata like its siblings.

## 9. Open questions for the owner

**Q1. The channel is not an Affiliate. How much to build now?**
Background: Twitch lets only Affiliates and Partners add single (non-repeating) entries; anyone can add weekly ones
(by the API reference's 403 wording). Today only weekly events could work for the owner.
- A. Build weekly entries only; single entries wait until the channel qualifies.
- B. Build both now; single entries are untested until then and say so in their failure.
- C. Wait until the channel is an Affiliate.
Recommendation: **B** (steps as written). The single-entry path is mostly the same code, and the planner needs it for
changed dates; it just cannot be tried.

**Q2. A cancelled date of a weekly event.**
Background: Twitch cancels only "the next" date, never a chosen later one.
- A. Wait until it is the next date, then cancel it (shows "Waiting for Twitch" until then).
- B. Refuse: "Twitch can't skip a week unless it is the next one," and leave it on.
- C. Turn the series into single entries (needs Affiliate).
Recommendation: **A**; if the channel is an Affiliate later, C for events with many changes.

**Q3. New events: ticked or not for Twitch?**
Background: Google starts ticked when set up and not members-only. The Twitch schedule is public to viewers.
- A. Ticked like Google.
- B. Never ticked; staff tick it.
Recommendation: **B**: a public entry should be a choice. (Templates can still carry a tick.)

**Q4. An event shorter than 30 minutes.** Twitch's minimum is 30.
- A. Send 30 minutes.
- B. Do not send it; the event says "Twitch needs at least 30 minutes."
Recommendation: **A** (a schedule slot, not a promise of an end time).

## 10. Assumptions checked

Assumptions checked: Twitch writes need a user token with `channel:manage:schedule` and a matching broadcaster
(read from the schedule reference, 2026-12-05); non-recurring creates are Affiliate/Partner only (the reference's 403
line); a recurring cancel hits only the next occurrence and a recurring delete removes the series (reference); Modbot has
no user sign-in today (TwitchSignIn.cs, twitch.mdx:11-12); a per-date store of entries is needed because Twitch gives no
custom id (reference lists none). **Not checked:** anything against real Twitch; `broadcaster_type` in Get Users and the
token validation address (pages not fetched); schedule endpoint rate cost; DST on weekly entries; Twitch's help-centre
rules (page 404).

## Owner's answers (2026-12-05)

The answers are the go-ahead to build.

- **Q1: B.** Build weekly and one-off entries now. One-off entries stay untried until the channel is an Affiliate, and say so if they fail. (As recommended.)
- **Q2: A.** A cancelled date of a weekly event waits until it is the next date, then is cancelled; the event shows "Waiting for Twitch" until then. (As recommended.)
- **Q3: A.** New events are ticked for Twitch by default, like Google. Not the recommended unticked.
  This changes: section 4.3 and Step 2 (`TicksByDefault` is true for Twitch when set up and not members-only, as in `CalendarGoogle.cs:89`); Step 6 (the form chip starts ticked in the same cases); the tests for these; the docs say it starts ticked. Members-only events still never go.
- **Q4: A.** An event shorter than 30 minutes is sent as 30 minutes. (As recommended.)
