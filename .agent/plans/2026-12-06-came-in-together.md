# Show who came in together and who is often here with (issue #25)

## What it does

- Instance list: people who joined within 10 seconds of each other get the same small mark (a letter: A, B, C...).
- Person card: "Came in with: names" and "Often here with: names", each name followed by that person's flag in
  brackets when they have one.
- It is shown as a fact, never a verdict: the words are "Came in with" and "Often here with", and each name in
  "Often here with" carries how many times ("Rin (4 times)"). No score, no "suspicious", no grouping label.

VRChat tells Modbot neither who invited whom nor who is friends with whom, so everything here is worked out from the
group's own join records (`modbot_event`, type `vrchat.instance.join`, one row per person per arrival a moderator's
client saw). No new data from VRChat, no new table.

## Decisions

| Thing | Decision |
|---|---|
| Together | Joined within 10 seconds of each other, in the same instance. Big bursts are not skipped. |
| Mark on the list | Joins in one instance are walked in order; a join within 10 seconds of the one before it is in the same group. Groups of two or more get a letter, in order of arrival. Only people seen arriving count (people already here when the moderator came have no arrival time). |
| Came in with (card) | The people who joined within 10 seconds of this person's most recent join, same instance. At most 5, in order of arrival. |
| Often here with (card) | People who joined within 10 seconds of this person in at least 3 separate visits in the last 90 days. At most 5, most visits first. |
| Smallest number of shared visits | 3. Two can be chance (one busy evening); three separate visits is a pattern. |
| Look-back | 90 days, from the server's clock (`IModbotClock`). |
| Who sees what | Marks and "Came in with": every paired device, as the roster and card are today. "Often here with": only a device whose owner can read the join entries in the audit log (`AuditVisibility.CanSeeType(held, FactType.InstanceJoined)`, i.e. View audit log). Everyone else gets no such line (the field is null). |
| Flag | The person's own flag reasons from `FlagRules` (the same words as the roster chip), only when they have one. |
| Purge rule | Nothing is stored: pairs are worked out when the card is read, from join records. A pair stops showing when its joins are past 90 days or when the join records are pruned by the existing retention. Nothing to purge separately. |

## Build

Server (`src/Modbot.Api/Features/Companion/Context/`):
- New `CameInTogether.cs`: the constants above; `Marks(...)` (pure, groups a list of (person, time)); `ReadAsync(...)`
  (one SQL read through `AnalyticsSql`, self-join of the person's joins in the last 90 days with the other joins in
  the same world and instance within 10 seconds, LEFT JOIN so a visit with nobody still counts as the latest visit;
  partition bound on both sides). Pure counting step kept separate so it is testable without a database.
- `ContextHandler.ContextAsync`: roster rows get `cameInGroup` (int, null when alone) from `people.Here` where
  `SeenArriving`, using `Since`. `ContextHandler.Describe` takes the group.
- `ContextHandler.UserAsync`: `UserSummaryDto` gets `cameInWith` and `oftenWith` (lists of person: subjectId,
  displayName, flag, visits for the second list). `oftenWith` only when `AuditVisibility.CanSeeType` allows.
- Flags for the listed people: `FlagRules.ReadAsync` once for all of them.

Companion (`src/Modbot.Companion/Overlay/OverlayContext.cs`): `RosterMember.CameInGroup`, `UserSummary.CameInWith`,
`UserSummary.OftenWith`, new record `TogetherPerson`. Older servers send none of it: null everywhere.

Overlay (`src/Modbot.Overlay/Views/`): `VRChatRosterRow` draws the letter mark (`TagChip`-style, small, screen-reader
name "Came in together, group A"); `PersonDetailLines` adds the two lines; `OverlayScreen` equality counts the new
fields so the screen redraws. Headset UI follows the panel rule: nothing new is a panel of its own, so it lives in the
main panel, which can already be locked, made click-through (the hand), grabbed and moved, sent back to its own spot,
with the spot saved. Nothing to add there.

UI board (`tools/ui-board`): person card positions `came-in-with` and `often-here-with` (and both in `all-lines`),
and a roster position with two marked groups (`Samples.cs`, `States.cs`).

Docs: `docs/content/docs/companion/overlay.mdx` (new section) and one line on `companion/index.mdx`.

## Tests (written, not run)

- `tests/Modbot.Api.Tests/Features/Companion/CameInTogetherTests.cs`: pure marks (10 seconds in, 11 out, chains,
  a crowd, people already here are not marked, singles unmarked); pure often count (2 visits not listed, 3 listed,
  outside 90 days not counted).
- `tests/Modbot.Api.Tests/Features/Companion/OverlayReadTests.cs`: roster carries the same `cameInGroup` for joiners
  within 10 seconds; card carries both lines for an owner with View audit log and only "Came in with" for one
  without; flag on a listed person.
- `tests/Modbot.Overlay.Tests/Views/OverlayPageTests.cs`: `PersonDetailLines` shows both lines, brackets the flag,
  leaves them out when null.

Not run: all of the above (repo rule: tests come at the end). Needs a headset or a real VRChat client: the look of the
mark in the VR panel and real join timing from a live client.
