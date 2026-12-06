# Companion health on the site (GitHub issue #5)

- **Date:** 2026-12-05
- **Status:** Plan. Owner approved the idea on the issue (2026-12-05). Not built. Three open questions at the end.
- **Issue:** Modbot/Modbot #5, "Companion app sends its own errors up to the site". The owner's comment widens it: admins see each paired moderator's companion health (version, last seen, log reading, clips on or off and why not recording, microphone, overlay state) and are told when one goes quiet during an event.

## 1. Goal

1. Each paired companion tells its server, every minute or so, how it is doing: version, whether the log is being read, whether clips are recording and if not why, whether the microphone is open, whether the overlay is up.
2. It also sends its own warnings and errors, in short plain lines (see 3.3).
3. The Health page gets a **Companions** card: one row per paired companion, with its owner, last heard, those states, and the recent error lines.
4. When a watched companion goes quiet while an event is on, the people who already get health emails are told once, and told once more when it is back.

## 2. What exists today

### 2.1 The companion

| Fact | Where |
|---|---|
| Everything the window shows is one record, `CompanionAppSnapshot`: servers, log status, overlay, clips, listening (microphone), warnings. | `src/Modbot.Companion/Presentation/CompanionAppState.cs:196-221` |
| Log reading: `LogHealthStatus` Idle, Healthy, Quiet, NotUnderstood. | `src/Modbot.Companion/Pipeline/LogHealth.cs:4-38` |
| Clips: `ClipsStatus.State` is a `ClipRecordingState` (Off, Waiting, Recording, NotOnThisMachine, FolderUnusable, NoWindow, NothingRecordedYet, VRChatMinimised, MinimisedNothingRecordedYet, RecordingOlderWay, ...) plus `LastProblem`. That enum is the "why not recording". | `src/Modbot.Companion/Clips/ClipRecordingRule.cs:6-60`, `:200-211` |
| Microphone: `ListeningStatus.State` (Off, NotOnThisMachine, Getting, NoModel, Waiting, Listening, NoMicrophone), `MicrophoneMissing`. The list of microphone names is in the same record and must not be sent. | `src/Modbot.Companion/Listening/ListeningRule.cs:6-27`, `:129-143` |
| Overlay: `OverlayStatus` has `On`, `State`, free-text `Detail`, `Problem`. | `src/Modbot.Companion/Presentation/CompanionAppState.cs:101-134` |
| The host builds those from live state once a tick, e.g. the clips status and the clip settings report. | `src/Modbot.Companion.App/Program.cs:1145-1160` |
| One `ServerConnection` per paired server holds a `ServerPairing` (address plus device token). Pause is per connection and means nothing is transmitted. | `src/Modbot.Companion/Ingest/ServerConnection.cs:43-51`, `:157-169`; `ServerPairing.cs:19-51` |
| Every companion endpoint is a method on `ServerPairing`; all use the device token as a bearer header. | `src/Modbot.Companion/Ingest/ServerPairing.cs:85-137` |
| The pattern for a small authenticated call with transient-failure handling. | `src/Modbot.Companion/Feedback/HttpFeedbackClient.cs:15-60` |
| The client's own log is Serilog to `%APPDATA%\Modbot\logs`, 7 daily files, at Verbose. | `src/Modbot.Companion.App/CompanionLog.cs:55-92` |
| **Claims that this plan reverses or narrows**: "no telemetry" on the ingest transport; "Modbot never uploads its own log"; "Nothing here is transmitted except the token"; "What it sends ... Nothing else". | `Ingest/IIngestTransport.cs:70-72`, `Ingest/HttpIngestTransport.cs:18`, `Ingest/ServerConnection.cs:43-47`, `Ingest/ServerPairing.cs:16-17`, `Companion.App/CompanionLog.cs:15-18`, `docs/content/docs/companion/settings.mdx:96-119` |
| A test copy of the companion must send nothing of its own. | `tests/Modbot.Companion.Tests/Startup/TestCopySendsNothingTests.cs:1-30` |

### 2.2 The server

| Fact | Where |
|---|---|
| A device is a `CompanionDevice`: id, token hash, version, platform, owner, `LastSeenAt`, `RevokedAt`. Table `CompanionDeviceRecord`. | `src/Modbot.Api/Features/Companion/Devices/CompanionDeviceStore.cs:28-37`; `src/Modbot.Core/Data/Entities/CompanionDeviceRecords.cs:16-60` |
| Every companion request goes through `DeviceAuthenticator`, which reads the version header and touches `LastSeenAt` at most every 5 minutes (`SeenWriteEvery`). Idle limit 90 days. | `Devices/DeviceAuthenticator.cs:59-83`, `:128-157` |
| Companion routes are one group, device token (not a cookie), excluded from the public API reference. | `src/Modbot.Api/Features/Companion/CompanionApi.cs:113-118` |
| Paired list: own devices, or everyone's with Manage users; returns version, platform, last seen. The web table shows Person, Platform, Version, Last seen. | `Companion/PairingCodes/PairingCodesEndpoint.cs:100-140`; `src/Modbot.Web/src/components/settings/PairedCompanionsSection.tsx:76-96` |
| Today the server learns about a device only as a by-product of requests it already makes (no new field, no new endpoint). That is stated as a rule for locations. This plan is the owner-approved exception for health. | `Companion/Alerts/DeviceLocations.cs:12-26`, `Alerts/ClipSettingsReports.cs:8-17` |
| Live link: sockets and polls counted in memory; "running" means a socket open or a poll in the last 60 s. | `Companion/Live/CompanionConnections.cs:11-70` |
| Clip settings (on, recording, minutes, send) already reach the server over the live link, memory only. | `Alerts/ClipSettingsReports.cs:21-55`; `src/Modbot.Shared/Clips/ClipSettingsReport.cs:26` |
| Health page: one `/api/health/sync` read behind `ViewOperationalLog`, drawn as `Part` cards, polled every 20 s. | `src/Modbot.Api/Features/Health/SyncHealthEndpoints.cs:72-181`; `src/Modbot.Web/src/pages/Health.tsx:52-145` |
| Health emails: `HealthAlertChecker` runs every 5 min (`HealthAlertService`), states per check in `HealthWatch`, raises through `INotifier` to the chosen `HealthAlertRecipients`, with a quiet time. Kinds `HealthProblem` and `HealthRecovered`. A "check" is a fixed name in `HealthChecks`, so a check per device does not fit it. | `Health/Alerts/HealthAlertChecker.cs:67-218`, `:359-405`; `Health/Alerts/HealthAlertService.cs:13-46`; `src/Modbot.Core/Data/Entities/HealthAlert.cs:23-125`; `src/Modbot.Core/Notifications/Notification.cs:33-36` |
| Calendar: `CalendarEvent.StartsAt` and `EndsAt` are the first occurrence; repeats are worked out from the rule, per date `OccurrenceStartsAt`. Step 2 must use the calendar's own occurrence reader, not copy the maths. | `src/Modbot.Core/Data/Entities/CalendarEvent.cs:44-46`, `:176-182`, `:407` |
| Latest migration at writing: `20261206033022_ClipRequestDeliveredAndReason`. | `src/Modbot.Core/Data/Migrations/` |

## 3. Design

### 3.1 What is sent

One report, small, JSON, gzip not needed. Field names in plain words:

```
POST /api/v{n}/companion/health        (device token; 204 on success)
{
  "sentAt":      "...",                 // companion clock, corrected by ServerClock; server stamps its own time too
  "paused":      false,                 // this server's pause switch
  "logReading":  "healthy",             // idle | healthy | quiet | notUnderstood
  "clips":       "recording",           // off | waiting | recording | recordingOlderWay | minimised | noWindow | nothingRecordedYet | folderUnusable | notOnThisMachine
  "microphone":  "listening",           // off | notOnThisMachine | getting | noModel | waiting | listening | noMicrophone
  "microphoneMissing": false,
  "overlay":     "on",                  // off | on | couldNotStart | notSetUp   (the state word only, never the free-text detail)
  "liveLink":    "live",                // off | connecting | live | polling | stopped
  "waiting":     0,                     // events waiting to be sent
  "errors":      [ { "at": "...", "level": "error", "area": "clips", "what": "Could not save the clip", "times": 3 } ]
}
```

Version and platform are not in the body: the server already reads them (`X-Modbot-Companion-Version`, `DeviceAuthenticator.cs:99-102`).

States are sent as the enum word, never as sentences; the web maps words to labels, so a reworded label never needs a companion update. An unknown word from a newer companion shows as the word itself.

### 3.2 What is never sent

Tokens or pairing codes; log contents of VRChat; the companion's log file; names, ids or addresses of people, worlds or instances; microphone or folder names or paths; the computer's name or Windows account; the free-text `Detail`/`LastProblem` strings (they can hold paths); exception messages and stacks.

### 3.3 Error lines

A Serilog sink in the companion keeps Warning and above. Each line is reduced to: time, level (`warning` or `error`), area (the log's own area tag, e.g. clips, overlay, live link, upload), and `what` = the **message template** (the fixed wording before values are filled in, e.g. `Could not save the clip {Reason}` becomes `Could not save the clip`) with the placeholders removed. Same line twice in a row counts up `times` instead of repeating. Last 20 kept in memory on the PC, only lines not yet sent go out, at most 20 per report. Nothing about the exception except its type name, in `area`-adjacent field `kind` (e.g. `IOException`). Reducing at the source, not at the server, means nothing sensitive crosses the wire to be filtered later.

### 3.4 How often

- Every 60 seconds while the companion runs, and at once when `clips`, `microphone`, `overlay`, `logReading`, `paused` or a new error line changes (no more than one report per 15 s).
- A final report on a clean exit with `liveLink: "stopped"` and `closing: true`, so a closed PC is told apart from a vanished one.
- Backoff on failure uses the existing `BackoffPolicy` (`Ingest/BackoffPolicy.cs:19-53`). A 401 stops it, like the other calls. A 429 is not retried.
- Per paired server, with that pairing's token. A moderator in two groups tells each group only that group's report (which is the same body; nothing identifies the other group).

### 3.5 Storage (server)

Two tables, both keyed to the device so a revoked device keeps its rows until the retention purge:

- `companion_health`: `device_id` (key), `reported_at` (server time, from `IModbotClock`), `paused`, `log_reading`, `clips`, `microphone`, `microphone_missing`, `overlay`, `live_link`, `waiting`, `closing`, plus `quiet_since` and `quiet_told_at` (state for alerts, section 3.7) and `watched` (bool, step 2). One row per device, replaced on each report. Writes are skipped when nothing changed and under 5 minutes passed, like `LastSeenAt` (`DeviceStanding.SeenIsDue`, `DeviceAuthenticator.cs:153-157`); the latest report is also held in memory so the Health page is never a minute behind.
- `companion_error`: `id`, `device_id`, `at`, `level`, `area`, `what`, `kind`, `times`. At most 50 per device (oldest dropped), at most 30 days (purged by the existing nightly retention pass; add a line to the data-retention page).

The report endpoint refuses a body over 8 KB, trims every text field (area 32, what 120, kind 64) and keeps only known levels. It is rate-limited per device to one report per 10 s (extra ones answered 429; the companion's 15 s floor stays under that).

### 3.6 Who sees it

- **Health page, Companions card:** accounts with `ViewOperationalLog`, the same line as the rest of the page (`SyncHealthEndpoints.cs:181`). New read `GET /api/health/companions`.
- **A moderator's own companion:** their row stays on Settings, Paired companions (`PairedCompanionsSection.tsx`); health columns there are shown only for their own devices and for people holding Manage users (the rule that list already follows, `PairingCodesEndpoint.cs:107-109`). No new permission.
- Error lines are in the same read; no separate permission.

### 3.7 Going quiet during an event

A new checker, `CompanionQuietChecker`, runs in the existing five-minute loop (`HealthAlertChecker.CheckEvery`; add it beside `HealthAlertChecker` in `HealthAlertService.RunOnceAsync`).

- **An event is on** when now is between an occurrence's start (minus 10 minutes) and its end, from the calendar's own occurrence reader, for any event in the managed group's calendar. No event, no alert; quiet outside events is normal (PCs are off).
- **Expected** companions: not revoked, owner still allowed (`DeviceStanding.OwnerMayUse`, `DeviceAuthenticator.cs:145-147`), and marked **Watch** (see Open question 2).
- **Quiet** = last report older than 15 minutes (three missed reports plus slack; the 5-minute touch write is not used because it is too coarse). A report with `closing: true` is not quiet, it is "closed"; a device whose last report said `paused: true` is not quiet either.
- State is on the device's `companion_health` row (`quiet_since`, `quiet_told_at`), so a restart does not repeat itself (same reasoning as `HealthWatch`, `HealthAlert.cs:70-74`).
- Raises through `INotifier` to the existing health-alert recipients (`HealthAlertChecker.cs:225-232`), as two new kinds beside `HealthProblem`/`HealthRecovered` (`Notification.cs:33-36`): `modbot.companion.quiet` and `modbot.companion.back`. `SameAs` is per device, so two moderators going quiet are two notices. Warning severity. Link `/health#companions`. Quiet time is the health card's own setting.
- The text names the person, not the PC: "Rin's companion has not been heard from since 19:40. Rin Event is on." (No explanatory text in UI; this is a notification, not UI text.)

## 4. Steps

Order: 1, 2, 3, 4 can be built in that order; 3 and 4 do not depend on each other once 1 is on staging. 5 and 6 come last. Per repo rule agents compile only (`dotnet build -c Release`, web typecheck/lint/build, `dotnet ef migrations has-pending-model-changes`); tests are written, not run, and listed in the report. All push to `staging`. Commit by explicit path.

### Step 1 - Server: receive and keep the report (about 12 files)

Read: `CompanionApi.cs`, `CompanionApiErrors.cs`, `Devices/DeviceAuthenticator.cs`, `Devices/DatabaseCompanionDeviceStore.cs`, `PairingCodes/PairingCodesEndpoint.cs`, `Health/SyncHealthEndpoints.cs`, `Health/HealthContracts.cs`, `Core/Data/Entities/CompanionDeviceRecords.cs`, `ModbotContext.cs` (registration), one earlier companion endpoint, e.g. `Companion/Chat/CompanionChatEndpoints.cs`, the retention job (find with `data-retention.mdx` terms).

Do:
- Shared contract `Modbot.Shared/Companion/CompanionHealthReport.cs` (record plus the allowed words), so server and companion cannot drift (precedent `Modbot.Shared/Clips/ClipSettingsReport.cs`).
- Entities `CompanionHealthRecord`, `CompanionErrorRecord`, DbContext sets, one migration named in plain words (e.g. `KeepCompanionHealth`).
- `POST /companion/health` in the companion group: authenticate through `DeviceAuthenticator`, size and field limits, per-device rate limit, upsert with the 5-minute write rule, append new error lines, trim to 50. Time from `IModbotClock` only.
- `GET /api/health/companions` behind `ViewOperationalLog`: one item per non-revoked device: owner name, version, platform, last heard, the states, `watched`, and the last 20 error lines. Never a token or hash.
- Retention: purge error lines over 30 days and health rows of revoked devices over 30 days, in the existing retention pass.

Acceptance:
- `dotnet build -c Release` clean; `has-pending-model-changes` clean.
- A report from a paired device with a valid token returns 204 and the read shows it; a revoked token gets the same 401 as every other route; a body over 8 KB is 413; a second report within 10 s is 429.
- No field of the read can hold a token, hash or path (check the DTO).
- Report with `closing: true` is stored as closed.

### Step 2 - Server: quiet during an event (about 8 files)

Read: `HealthAlertChecker.cs`, `HealthAlertService.cs`, `Notification.cs`, the calendar's occurrence reader (find it from `CalendarEvent.cs:407` and the calendar spec, section on repeats), `DeviceAuthenticator.cs` (`OwnerMayUse`), the Step 1 store.

Do:
- `watched` flag: `PUT /api/health/companions/{deviceId}/watch` (`ManageSettings`, same as the health alert card's own write; check `HealthAlertEndpoints.cs` for the permission it uses and copy it).
- `CompanionQuietChecker` as in 3.7; two notification kinds; wire into `HealthAlertService`.
- Nothing is raised when no recipients are chosen (the same silent state as `HealthAlertChecker.cs:62-65` comments).

Acceptance:
- Build clean.
- With a fake clock: event on, watched device silent 16 min -> one notification; still silent next pass -> none (state held); report arrives -> one "back"; no event on -> none; paused or closing -> none; revoked -> none; restart in the middle -> no repeat.

### Step 3 - Companion: build and send the report (about 14 files)

Read: `Presentation/CompanionAppState.cs`, `Clips/ClipRecordingRule.cs`, `Listening/ListeningRule.cs`, `Pipeline/LogHealth.cs`, `Ingest/ServerPairing.cs`, `Ingest/ServerConnection.cs`, `Ingest/BackoffPolicy.cs`, `Feedback/HttpFeedbackClient.cs`, `Companion.App/CompanionLog.cs`, `Companion.App/Program.cs` (the tick near 1145 and where HTTP clients are made), `Startup/DataFolder` (test copy rule), `Presentation/CompanionSettings` (where a switch is kept), `Companion.App/MainWindow.cs` settings page.

Do:
- `ServerPairing.HealthEndpoint()` beside the others.
- `CompanionHealthReportBuilder` (pure: snapshot in, `CompanionHealthReport` out; the enum-to-word mapping lives here, no free text copied).
- `ErrorLineSink` (Serilog sink, Warning and up, template only, merge repeats, 20 in memory).
- `CompanionHealthSender`: timer 60 s plus change trigger with a 15 s floor, one per live pairing, `BackoffPolicy`, stops on 401, sends the closing report on clean exit. Off in a test copy (`DataFolder.IsTestCopy`).
- The moderator's switch (Open question 1). Whichever option is picked, the switch lives on the Settings page beside Modbot Cloud backup, labelled "Send health to the server".
- Update the five comments that say "no telemetry"/"nothing else" so they say what is true now (list in 2.1).

Acceptance:
- Both projects build clean.
- Run against the localhost stack (`http://localhost:8080`, localhost sign-in per CLAUDE.md): the Health page read shows the companion within a minute, states change within 15 s of the change, error lines appear without placeholders or paths.
- With the switch off (or a test copy) no request to `/companion/health` is made (read the log or network).
- Paused server: report still goes with `paused: true` only if Open question 3 says so.

### Step 4 - Web: Companions card on Health (about 8 files)

Read: `pages/Health.tsx` (a `Part` card such as `Logs` or `EmailQueue` at `:1146-1190`), `lib/api` (health calls), `components/settings/PairedCompanionsSection.tsx`, `components/ui/data-table`, `lib/permissions.ts`, one test of the Health page if present.

Do:
- `api.companionHealth()` and `api.setCompanionWatch()` with types.
- A `Companions` part (`id="companions"`, so `/health#companions` from the notification works): table columns **Person**, **Version**, **Last heard**, **Log**, **Clips**, **Microphone**, **Overlay**, **Watch** (tick). Colour only when a state is a problem (log not understood, clips folder unusable, no microphone, overlay could not start, quiet). Rows open to show the last error lines (time, level, area, wording). No explanatory text; no captions.
- Words for each state in one lookup file, with the unknown-word fallback.
- On Paired companions: the same health columns for own devices (rule from 3.6).

Acceptance:
- `typecheck`, `lint`, `build` clean.
- On localhost: card shows the paired companion, updates within the page's 20 s poll, Watch tick saves and survives reload, a 403 reads "You do not have permission to see Modbot's health." like the rest of the page.
- Phone width check per `reference_phone-width-check-in-chrome` notes: table scrolls or collapses, no overflow.
- No new link-preview tags needed (no new page).

### Step 5 - Tests (written, not run by the builder; about 12 files)

- Api tests: report endpoint (auth, limits, rate, upsert, trim), read endpoint (permission, no secrets), quiet checker (the cases in step 2 acceptance), retention purge.
- Companion tests: builder maps every enum member to a word (a test that fails when a new `ClipRecordingState` is added without a word), error sink drops values, merges repeats, never carries an exception message; sender backoff, 401 stop, test copy sends nothing (extend `TestCopySendsNothingTests`), switch off sends nothing, pause behaviour.
- Web: component test for the card if the repo tests pages.
- A guard test that the report type has no free-text field longer than 120 characters except `errors[].what`.

Acceptance: the builder lists the tests written and not run. The batch tester runs everything, fixes failures, takes CI green on master.

### Step 6 - Docs (about 8 files; no code)

See section 6. Acceptance: every claim in them is true of the built code; `not-built-yet.mdx` has nothing to remove (check); docs site builds.

## 5. Risks

| Risk | What to do |
|---|---|
| Reverses a written promise ("no telemetry", "never uploads its own log"). A moderator who read it is surprised. | Say it plainly in the docs and the privacy page, update every comment, ship the switch (Open question 1), and say what is sent in the companion's own settings page. |
| An error line leaks something (a path, a name, a world id). | Send only the message template with placeholders removed; area and exception type name; no messages or stacks; a test with a path-bearing exception. |
| Alert noise: a PC that sleeps at event time. | Only watched companions; only during an event; 15-minute threshold; once, then once on return; closing and paused are not quiet. |
| Event times wrong for repeating events or time zones. | Use the calendar's own occurrence reader; test with a repeating event across a daylight-saving change. |
| Clock: companion time is wrong. | Server stamps receipt with `IModbotClock`; `sentAt` is shown at most as a hint and never used for quiet. |
| Write load: every companion upserts every minute. | In-memory latest plus a DB write only on change or every 5 minutes (same rule as last-seen). |
| Old companions send nothing, and look quiet. | A row with no report shows "No report" and the version; the alert only counts watched companions that have reported at least once since the feature shipped. |
| Server older than companion: `/health` returns 404. | The sender treats 404 as "not supported", stops for the session, no error line. |
| The device token reaches one more endpoint. | It is the same group, same authenticator; the endpoint can only write that device's own health. Say so in the authenticator's remarks. |
| Other sessions share this checkout. | Builders work in their own worktree; commit by explicit path. |

## 6. Docs pages

Per CLAUDE.md "every feature gets a page":
- **New** `docs/content/docs/companion/health.mdx`: what the companion reports, what it never sends, how often, the switch, what the Health card shows, how to read each state word. Add to `companion/meta.json` and one line to `companion/index.mdx`.
- **Update** `docs/content/docs/companion/settings.mdx`: the new switch; fix lines 96-119 that say what is never sent (the client's own log is still not sent, but error lines now are, in reduced form).
- **Update** `docs/content/docs/privacy.mdx` (companion section, around lines 360-425): the privacy policy line the issue asks for (what is sent, who sees it, 30 days, the switch).
- **Update** `docs/content/docs/self-hosting/health.mdx` (Companions card), `self-hosting/alerts.mdx` (the two new notices and the Watch tick), `self-hosting/data-retention.mdx` (30 days for error lines).
- **Update** `docs/content/docs/companion/pairing.mdx` if it says what pairing allows the server to learn.
- **Update** the Introduction (`docs/content/docs/index.mdx`) companion paragraph: one clause.
- `docs/content/docs/not-built-yet.mdx`: check it does not list this; nothing to remove expected.
- The API reference is made from `docs/openapi/modbot.json`; the companion group is excluded from it (`CompanionApi.cs:115`), so no change there.

## 7. Decided (not asked)

1. **What is sent:** health states always; errors and warnings both, in reduced form (3.3). Not info lines, not log contents.
2. **Kept:** latest health per device (replaced each time); error lines 30 days and at most 50 per device; revoked devices' rows go with the same purge.
3. **Where and who:** Health page, Companions card, `ViewOperationalLog`; own row on Paired companions; no new permission.
4. **Telling:** the existing health-alert recipients, through `INotifier`, two new kinds, per device, once each way.
5. **Quiet means** 15 minutes without a report, only while a calendar event is on (from 10 minutes before the start), only for watched companions; closing and paused do not count.
6. **Transport:** its own small endpoint, not the live link: the live link is optional and the clip settings it carries are memory-only; health must work for a companion that has no live link and must be stored.
7. **Words:** states are sent as words and labelled on the site; no sentences from the companion; plain names (no "heartbeat", "telemetry", "stale"): the card is **Companions**, the tick is **Watch**, the state is **quiet**.
8. **Cadence:** 60 seconds, and on change with a 15 second floor.
9. **Test copy and old servers:** a test copy sends nothing; a 404 from an older server stops the sender quietly.

## 8. Open questions for the owner

**1. Can a moderator turn it off?**
Pairing is already a deliberate act by the moderator, and the pause switch already stops what they report. This is new data about their PC, though, and the companion's own docs currently say it sends nothing like it. A moderator who turns it off looks "quiet" to admins unless the site is told.
- A. No switch. Sent whenever paired and not paused. Simplest; strongest for the admin; a promise change moderators cannot refuse.
- B. On by default, with a switch on the companion's settings page. Off sends one last report saying "turned off", so the site shows "Turned off by the moderator" instead of an alarm, and never alerts.
- C. Off until the moderator turns it on. Most private; most rows will be empty.
- **Recommend B.**

**2. Which companions are watched for "gone quiet"?**
PCs are off most of the time, and not every moderator is at every event. Watching all of them would email about people who were never coming. Health alerts so far are all explicit and off until chosen.
- A. Every companion heard from in the last 7 days.
- B. Only the ones an admin ticks (the **Watch** column). Nothing watched until ticked.
- C. Only companions that were in an instance in the last hour before the event began.
- **Recommend B.**

**3. While a moderator has paused a server, does health still go?**
Today pause means "nothing is transmitted" (`ServerConnection.cs:49`), written so a moderator can stop being reported. Health would still say "paused" so admins know why a companion is silent, instead of reading it as broken.
- A. Pause stops everything including health. A paused companion looks quiet (not alerted; shown as "Paused" from the last report).
- B. Health keeps going while paused and says `paused`, with no log or error lines. Docs for pause change to say so.
- C. Health keeps going while paused, errors included.
- **Recommend B.**

## 9. Assumptions checked

Assumptions checked: the companion has no health or error upload today (read `IIngestTransport.cs:70-72`, `ServerPairing.cs:85-137`, `CompanionLog.cs:15-18`); the server already has per-device version and last-seen (`CompanionDeviceStore.cs:28-37`, `DeviceAuthenticator.cs:80`); health alert recipients, quiet time and `INotifier` exist and can take new kinds (`HealthAlertChecker.cs:225-232`, `Notification.cs:33-36`); the Health page is gated by `ViewOperationalLog` (`SyncHealthEndpoints.cs:181`); the calendar has event start and end per occurrence (`CalendarEvent.cs:176-182`, `:407`). **Not checked:** the name of the calendar's occurrence reader (step 2 finds it); the retention job's name (step 1 finds it); whether `ModbotContext` has a convention for new tables beyond the latest migration; the exact permission `HealthAlertEndpoints.cs` uses for its writes (step 2 copies it); that Serilog message templates survive in the companion's log calls (the sink must be tested against real calls); the issue text was read through the public API without sign-in and has the one comment quoted in the header.

## Owner's answers (2026-12-05)

The answers are the go-ahead to build.

1. **Q1: B.** On by default, with a switch on the companion's settings page. Switching it off sends one last "turned off" note, so admins see "Turned off by the moderator" instead of an alarm. (As recommended.)
2. **Q2: A.** Every companion heard from in the last 7 days gets the "gone quiet" alert. Not the recommended tick-to-watch.
   This changes: section 3.7 and Step 2 (the expected companions are every non-revoked, owner-allowed companion heard from in the last 7 days, not those marked Watch); Step 1 (no `watched` flag in the store); Step 4 (no Watch column or tick, no `PUT /api/health/companions/{deviceId}/watch`); Step 5 (tests for the watch write are dropped; a test that a companion last heard 8 days ago is not alerted is added); the Risks line about alert noise (the 7-day window is now the guard); Docs (no Watch tick in `alerts.mdx`).
3. **Q3: A.** Pause stops everything, health included. A paused companion is shown as "Paused" from its last report, with no alert.
   This changes: Step 3 (no report goes while paused; the line "Paused server: report still goes with `paused: true`" is dropped); the `paused` field of section 3.1 (not sent while paused); the docs for pause stay as they are. Step 2 must not alert a companion whose last report said it was paused.
