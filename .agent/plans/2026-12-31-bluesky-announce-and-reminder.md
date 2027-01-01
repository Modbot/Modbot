# Bluesky: an announcement post and a reminder post for calendar events

Planned 2026-12-31 (Fable planner; the user's answers below). Nothing built yet.

Why: today a date's Bluesky post row is only made once its post time comes (`CalendarBlueskyPlanner.ReconcileAsync`,
`Want.Due`), so with "1 day before" nothing exists or shows until a day before. The user wants an upcoming event
announced as soon as possible, and a second post near or at the start as a reminder.

## User's answers (2026-12-31)

1. **Repeating events: B.** Announce each date, once the date before it has ended (not once per series).
2. **Word or picture edit after the announcement is out: B.** Bluesky posts can't be edited: delete it and post again.
3. **Cancel:** delete the posts (announcement and reminder) about dates not started, then post a new short post saying
   the event (or that date) is cancelled. One cancel post per cancelled date, not a reply.
4. **Reminder choices:** keep all of them (3 days and 1 week too), and add At the start.

## The model

Two kinds of post in the same planner.

| Post | Kind | Keyed by | When |
|---|---|---|---|
| Announcement (new) | `PostKinds.Announced` (`"announced"`, defined in `Post.cs:69`, unused today) | event + the date it names | about 1 minute after the event is live with Bluesky on; for a series, once the date before has ended |
| Reminder (today's post) | `PostKinds.EventDate` (unchanged) | event + date start | the chosen time before each date |
| Cancelled (new) | `PostKinds.Cancelled` (exists) | event + date start | when a date not yet started is cancelled, after its earlier posts are deleted |

The unique index `ux_post_event_kind_date` (event, kind, date start) already allows one of each per date. Reusing
`EventDate` as the reminder keeps existing rows, the pin, the first-join reply and the status-list lines working.

## 1. Announcement
- Wanted when: the event is Scheduled or Open, not deleted, `PublishToBluesky` on, and the new `BlueskyAnnounce` on.
- The trigger covers made, published from draft and Bluesky switched on: the planner sees a live event with no
  announcement row for the date, after the 30-second settle.
- It names the next date that has not started. For a series (answer 1B), the next date is announced once the date
  before has ended.
- Far enough: that date's reminder is more than 3 hours away (constant `AnnounceGap`). Too close → the row is written
  as Skipped ("Too close to the start.") and the reminder goes alone. A Skipped one comes back only if the date moves
  far enough away.

## 2. Reminder
- Choices: At the start (0, new), 1 hour before, 1 day before, 3 days before, 1 week before. Add 0 to
  `CalendarBlueskyText.BeforeChoices`.
- The default for new events goes from 1 day to 1 hour before (`DefaultBeforeMinutes` 1440 → 60, and
  `DEFAULT_BLUESKY_BEFORE` in the web).
- At the start needs three planner fixes:
  - Make reminder rows when due within the next 2 minutes (the sender still waits for `SendAt`).
  - Widen the Waiting-posts query to dates started within the late limit, so a last-second cancel still skips it.
  - `PostRules.LateLimitFor`: 15 minutes for an at-start reminder.

## 3. Edits after posting (answer 2B)
- Words, picture or tags changed: a Posted announcement or reminder is deleted and posted again. An unsent one is
  rewritten.
- A time change: delete the old one and post for the new time. This falls out of the date key.

## 4. Cancel and delete (answer 3)
- Cancel the event, or cancel one date: posts about dates not started are deleted on Bluesky and unsent ones skipped,
  then a Cancelled post goes for each cancelled date not yet started (text: "Cancelled" / title / the time it was
  planned for / link).
- Delete the event, or switch Bluesky off: delete the posts, with no Cancelled post. Switching Announce off is not a
  cancel: it deletes the announcements and makes nothing. (Changed 2026-12-31: a cancel gets a Cancelled post
  whether Announce is on or off, as long as a post about the date went out.)
- Posts about dates that started stay.
- Existing guards stay: at most 3 deletes a pass, no retry on a rate limit, nothing while Posting is off.

## 5. Wording
`CalendarBlueskyText.For(...)` gets a lead line, as constants:
- Announcement: `Coming soon`.
- Reminder, by its choice: `Starting now` (at the start), `Starting soon` (1 hour), `Reminder` (1 day or more).
- Cancelled: `Cancelled`.
The lead line is never cut; the description gives way first to fit 300. The link, pictures, video, GIF, who can reply
and languages are the same for announcement and reminder. The form preview uses the same code.

## 6. Existing events
A migration adds `calendar_event.bluesky_announce` (bool): false where `publish_to_bluesky` is already true (those
keep today's single post, with no surprise posts), true elsewhere. The entity's initializer is true. Existing
before-minutes values stay valid. `BlueskyAnnounce` is series-level only. Add it to the contracts, endpoints, audit
fields, templates, web types, and regenerate openapi.

## 7. UI (Bluesky tab, `CalendarEventForm.tsx` ~1650)
- Checkbox **Announce now**.
- A select labelled **Reminder** (was "Post it").
- The preview gets a switch: **Announcement | Reminder**.
- No helper text.

## 8. Status list
Builds on the bluesky-status-line chip (Bluesky lines): separate lines **Bluesky announcement**, **Bluesky reminder**
(and **Bluesky cancelled** once sent). Waiting until <time>, Published (Open), Failed with the error, or
"Not sent · Too close to the start."

## 9. Limits and duplicates
- Never twice: the unique index per (event, kind, date). The planner clears and re-reads on `DbUpdateException`.
- No new Bluesky calls (only create and delete).
- New guard: announcement and cancelled rows are made only while Bluesky posts sent in the last hour plus those waiting
  are under 7 (`PostRules.PerSitePerHour` is 10); otherwise wait a pass.
- Pin: for the next date, its reminder if out, else its announcement.
- First-join reply: parent is the reminder, else the announcement for that date.

## 10. Tests (written, not run) and docs
- Planner tests:
  - announced once when made, published or switched on
  - skipped when too close
  - a series announces each date once the one before ends
  - a word edit reposts
  - a time move reposts
  - cancel deletes and posts Cancelled
  - delete posts nothing
  - a migrated event gets none
  - an at-start row is made, and cancelled late
  - the hourly guard
  - a restart makes no second post
- Text tests: the leads.
- `PostRules`: the 15-minute late limit.
- Pin and first-join fallbacks, site text (0 valid), templates, web defaults.
- Docs: `calendar.mdx` (Bluesky sections, changes and date tables, pin and first-join), `bluesky.mdx` (the pin), and a
  dated amendment in `.agent/specs/2026-10-03-modbot-posts-design.md`.

Critical files: `CalendarBlueskyPlanner.cs`, `CalendarBlueskyText.cs`, `CalendarEvent.cs` plus a migration,
`CalendarBlueskyPin.cs`, `CalendarEventForm.tsx`.
