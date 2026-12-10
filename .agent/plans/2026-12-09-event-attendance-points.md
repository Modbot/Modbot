# Points for attending events, seen by staff

Issue #40. Size M. Approved 2026-12-05.

## Goal

Members earn points automatically for coming to events. Staff see a running tally per member
(so regulars are easy to spot and thank). Members never see it.

## What exists

- `EventAttendance` says who came to each date of an event.
- `MemberMilestoneCounter.CountDatesAsync` writes one `event_attendee` row per person and date, once the
  date's instance has closed. The key (`user_id`, `event_id`, `occurrence_starts_at`) makes a second count
  of the same date write nothing.
- No points exist anywhere.

## Tables

One new table, `member_point`: the ledger. One row per award.

| Column | Meaning |
|---|---|
| `user_id` | VRChat user id (text). |
| `event_id`, `occurrence_starts_at` | The date of the event the award is for. |
| `points` | How many points this award gave, as the setting was when it was given. |
| `reason` | Plain words, `Came to <event title>`. |
| `awarded_at` | When Modbot gave it (from `IModbotClock`). |

Key: (`user_id`, `event_id`, `occurrence_starts_at`). An attendance that is counted twice by a restart or a
second copy of Modbot writes the same row once, so no second award. A total is the sum of a person's rows,
so it can always be explained row by row. Index on `user_id` is the key's first column, so no extra index.

One new setting column, `settings.points_per_event` (int, default 1).

## When points are awarded

Inside `MemberMilestoneCounter.RunOnceAsync`, after the dates are counted: one step, `AwardPointsAsync`,
gives a row to every `event_attendee` row that has no ledger row yet (`INSERT ... SELECT ... ON CONFLICT DO
NOTHING`, up to `PointsPerPass` rows at a time, repeated until it has caught up, oldest first). So:

- A date earns points as soon as it is counted, on the same five-minute pass.
- History already counted earns points at the next pass, at the rate set then. Nothing is given by hand.
- Changing the setting later changes only awards not yet made; rows already in the ledger keep their points.
- A purge of a person deletes their ledger rows with their `event_attendee` rows.

## The setting

`Settings.PointsPerEvent`, 1 to start, 1 to 1000. It sits on the existing Settings -> Discord -> Member
milestones card as one more number ("Points per event"), through the existing endpoint
(`/api/settings/discord-milestones`, Change settings), and is written to the settings change record.

## Staff screens

Read with **See profiles** (`ViewProfile`), a permission that already exists; no new permission.
Members never get an endpoint: both reads are behind the staff permission.

- `GET /api/points/person?person=<vrchat id>`: the total, how many awards, and the latest awards with their
  date and reason. Shown as a **Points** panel on the person's profile (hidden while they have none).
- `GET /api/points`: a plain list of totals, most points first, then the most recent event, then user id: name, last
  date. Shown on a new **Points** page under Community (after Supporters, needs See profiles, no `g` letter).
  A name opens the person's profile.

## Docs

New page `docs/content/docs/moderation/points.mdx`, one line in `moderation/index.mdx`, the page in
`meta.json`, the new setting row on the Member milestones page, the kept data in `privacy.mdx`, and the
API reference document regenerated. Not in `not-built-yet.mdx` (checked).

## Tests (written, not run)

- Counter: an attendance earns the setting's points; a second pass and a second copy give no second award;
  a changed setting does not change old awards; history already counted is awarded.
- Endpoints: the person total and the list, 403 without See profiles.
- Settings: `pointsPerEvent` default, saved, refused outside 1 to 1000.
- Web: nav test for the new page.
