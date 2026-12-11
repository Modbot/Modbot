# Outside access: the list (issues #6, #18, #19)

Short design for the one list in code. The long plan is `.agent/plans/2026-12-05-outside-exposure.md`
(endpoint table, limits, warning, owner's page). This file says what the list is and how it is kept true.

## The list

`OutsideAccessList` (`src/Modbot.Api/Features/OutsideAccess/`) holds every address that answers without a
sign-in, in groups. A group has: a key, a plain name, its routes (method, address, size cap), the Settings
switch that turns it on (none = always), its limits, the secrets it uses, what already protects it and stays,
and anything else steps 3 to 5 add.

- Limits are per minute unless a group says otherwise (AI app sign-up: per hour). Kinds: each visitor, each
  visitor with no key, each key, wrong tries only, all visitors together. NOT MEASURED: generous floors.
- A size cap of none means no body, or no number in the plan: the host default (1 MiB) applies from step 3.
- Switch columns and secret columns are written with `nameof`, so a renamed column breaks the build.

## What keeps it true

- `OutsideAccessListTests` (Api.Tests) maps the app and lists every route carrying `AllowAnonymous`. It fails
  when one is not in the list, and when the list names one the app does not map. No database.
- The host maps health, the API reference and the app itself in `Program.cs`. They are listed by hand with owner
  `Host`; `OutsideAccessHostRoutesTests` (Server.Tests) checks the health addresses against the constants that
  map them. The API reference and the app are not checked by a test (Program.cs has no test entry point).

## Count against the plan

The plan counted 75 routes in 18 groups at `staging` 302beba0c. The code now has 80 routes in 22 groups.

| | Routes |
|---|---|
| Plan | 75 |
| Companion routes added since: find, rules, health report, standing | +4 |
| Twitch sign-in callback (`/api/twitch/callback`), missing from the plan's table | +1 |
| Now | 80 (74 mapped by the API, 6 by the host) |

The 22 groups are the plan's table rows, with: version, server info and demo in one; sign-out, forgot password
and sign-in in one; invite, reset and event links in one (the plan's 60 a minute row); Ko-fi and Patreon apart
(each has its own switch and secret); AI app sign-up apart (its limit is per hour); companion pairing apart
(its own limit and size cap). The plan's "18" matches no grouping of its own table.

## Placeholders to confirm

The plan's limits table has no row for the live update sockets (60 a minute each visitor) or the Twitch sign-in
callback (20 a minute, as Bluesky). Both are NOT MEASURED placeholders in the list.
