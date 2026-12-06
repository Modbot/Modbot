# Google Calendar changes come back into Modbot (issue #38)

A moderator who fixes a time or title on the Google calendar no longer loses it the next time Modbot
changes that event. Where Google and Modbot both changed the same thing, Modbot wins and is written
back to Google. Spec context: `.agent/specs/2026-10-03-modbot-google-calendar-design.md` (it said
"changes made on Google aren't read back"; this plan reverses that).

## How "Modbot wins" works

Modbot keeps what Google held the last time Modbot wrote or read the event: title, start, end, and a
hash of the other fields (the "seen" values, four new columns on the Google place row). Then for each
field:

| Google changed it | Modbot changed it | Result |
|---|---|---|
| no | any | nothing to read; Modbot's own write goes out as today |
| yes | no | the change comes in to Modbot (title, times only) |
| yes | yes | Modbot's value stays and is written back; the event says it was replaced |

"Google changed" = Google's value differs from the seen value. "Modbot changed" = the value Modbot
would send now differs from the seen value. A place with no seen values yet (written before this
change) takes Google's current values as the starting point once; nothing comes in or is replaced
that time.

## Fields

Come in (two-way): the title and the start and end of the event (for a repeating event, of the
series: an "all events" edit). A title typed on Google goes to the Google title if the event has one
of its own, else to the shared title; the "Cancelled: " prefix is taken off first.

One-way (Modbot overrules, and says so): description, world and location, colour, busy or free, the
repeat rule and its excluded dates, time zone, an all-day change, a title too long to keep, an end
before the start. Also a single date of a repeating event moved, retitled or cancelled on Google: it is
put back as Modbot has it (a date row with the "again" marker makes the existing date write send the
planned date back).

## How changes are found

- A read of the calendar's changes: `events.list` with `updatedMin`, `orderBy=updated`,
  `showDeleted=true`, `singleEvents=false`, 100 per page, only the fields Modbot compares. Deleted
  events are included by Google when `updatedMin` is set. Items are matched to Modbot events by the
  Google event id on the place (and `recurringEventId` for one date of a series), not by private
  properties, which a deleted event does not carry.
- Once a minute at most (`GoogleReadAt` on Settings), at most three pages a pass, resumed from
  `GoogleReadFrom` (the newest `updated` seen, minus two minutes of overlap; handling an item twice
  does nothing). First read starts at the oldest Google place's last write.
- Before every update to Google Modbot reads that one event (`events.get`) and runs the same check, so
  a change made on Google a few seconds before a Modbot edit is taken in or replaced knowingly, never
  lost unseen. If a change came in, the write waits for the next pass (the event's fingerprint moved).
- Only events that want to be on Google now (Scheduled or Open) take changes in; finished and
  cancelled ones are left alone.

## Deleted on Google

Modbot wins: the existing "made again with the next id" path runs at once instead of at the next
write; the event says "Made again after it was deleted on Google". Anything a moderator makes new on
Google (a split series, a copy) is not Modbot's and is left alone.

## What the moderator sees

The Google row of the event details (`EventDetails.tsx`) shows one short line from `GoogleNote`:
"Took in a new title from Google", "... time ...", "... title and time ...", "Replaced a change
made on Google", "Made again after it was deleted on Google". No explanation text. A fact
`PlannedEventChanged` (`on: google`) is recorded when something came in.

## Quota

Google allows far more than Modbot uses: one list call a minute (1,440 a day) plus one `events.get`
per write, inside the existing ten calls a pass (`MostCallsAPass`) and Google's 600 a minute. Reads
count in the same pass budget as writes, never retry a 429, and stop with the same cold stop
(`GoogleStoppedUntil`).

## Build steps

1. This plan.
2. Data: place columns `GoogleSeenTitle`, `GoogleSeenStartsAt`, `GoogleSeenEndsAt`, `GoogleSeenRest`,
   `GoogleNote`, `GoogleNoteAt`; Settings `GoogleReadFrom`, `GoogleReadAt`; migration.
3. Core: `GoogleCalendarClient.ListChangesAsync`; `CalendarGoogleRead` (parse a Google event, the
   seen values, the compare).
4. Publisher: read step before the sending loop, read before write, the take-in, replace and delete
   paths, seen values written from every answer.
5. Contract `CalendarPlaceView.Note`, web row line, fact sentence.
6. Tests with `FakeGoogle` (list answer, `updated` stamps, an edit helper); docs
   (`google-calendar.mdx`, `not-built-yet.mdx`, calendar.mdx mention if any).

## Needs a real Google calendar

Whether Google answers `events.list` with `updatedMin` and `showDeleted` the way the plan says, what
a deleted or edited single date looks like in the list, and whether the answer to an update carries
the same normalised text as a later list. Tests use `FakeGoogle` only.
