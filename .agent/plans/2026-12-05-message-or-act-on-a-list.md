# Plan: message or act on a list (issue #14)

- **Date:** 2026-12-05
- **Issue:** Modbot/Modbot#14, "Message or act on a list"
- **Status:** Plan only. Nothing built. Needs the owner's answers in section 7 before step 1.
- **Narrows:** lists design §8 ("Announce" and "Bulk targeting" left out on purpose, 2026-10-01); giveaways design §9 ("No direct messages to winners"). Both are reopened here by the owner's issue.

## 1. Goal

A moderator opens a saved list, picks an action, sees exactly who it will touch, confirms, and Modbot does it one person at a time, slowly, with a stop button and a record. First cut: **message the list on Discord** and **give or take a group role for the list**. It is also the first thing the "Act on many at once" permission does.

## 2. What exists today

| Piece | Where |
|---|---|
| A list is a name + rule tree, never a copy of who matched. People come from `GiveawayRuleChecker.PeopleAsync`, bounded at 50,000, sorted by name then key | `.agent/specs/2026-10-01-lists-design.md` §2, §5 |
| Lists can be looked at, exported, named in a giveaway or auto-invites. "What a list never does is act by itself" | lists design §1 |
| Announce and bulk targeting left out; "the preview list viewed in this session before execution is offered belongs to that work" | lists design §8 (lines 223-235) |
| Export is a POST, recorded before the file goes, as `modbot.list.export`, never carries the people | lists design §7; `FactType.cs:885` |
| Seeing a list needs See members + See profiles; making one `ManageLists` | lists design §6 |
| `BulkAction` is bit 12 and does nothing; catalog says "Act on many at once" / "Does nothing." | `src/Modbot.Core/Data/Entities/ModbotPermissions.cs:53`; `src/Modbot.Api/Auth/PermissionCatalog.cs:52` |
| Bulk safeguards were designed in M4 §5: preview with deselect, typed count above a threshold, serialised through the gate, cancellable, one reversal handle, owner can cap or disable | `.agent/specs/2026-09-11-m4-moderation-actions-design.md:125-138` |
| Docs say it is not built | `docs/content/docs/not-built-yet.mdx:18`; `docs/content/docs/accounts/roles-and-permissions.mdx:419-423` |
| Roles from lists: Discord roles only, a pass a minute, 50 changes a pass, a brake, a switch off by default, a preview, a stop fact | `src/Modbot.Discord/Sync/ListRoleSync.cs:48` (`MaxChangesPerPass`), `.agent/specs/2026-10-02-discord-roles-from-lists-design.md` §5-§7; `FactType.cs:1008-1044` |
| Group role change by one request: `GroupRoles.GiveAsync` / `TakeAsync`, through `IVRChatGate`, `...WithHttpInfoAsync`, endpoint class `ModerationWrite`, a Background priority for sweeps, Interactive for a person pressing | `src/Modbot.VRChat/Moderation/GroupRoles.cs:38-55`; API endpoint `src/Modbot.Api/Features/GroupPage/GroupMemberRoleEndpoints.cs:45-185` writes `GroupRoleGiven`/`GroupRoleTaken` facts (line 167) |
| Rate: `ModerationWrite` hard max 0.3 req/s, interactive backstop, resource scoped; a 429 cold stops that class and is never retried | `src/Modbot.VRChat/RateLimiting/RateLimitOptions.cs:418-422`; foundation spec §4.3 (line 451, 518) |
| Role changes' rate is "not measured", deliberately low, §4.3.4 question still open | `GroupRoles.cs` remarks; foundation §4.3.4 (line 1134) |
| Discord DM: `IDiscordMessenger.SendDirectMessageAsync(discordUserId, text)` returns `SendOutcome`; the gateway has the richer `SendDirectMessageAsync` with link buttons and `DirectMessagesClosed` | `src/Modbot.Core/Discord/IDiscordMessenger.cs:19`; `src/Modbot.Discord/Gateway/IDiscordGateway.cs:1349,1378`; `src/Modbot.Discord/Calendar/EventAlertMessages.cs:389-428` (claim first, send, never twice, DMs closed recorded) |
| VRChat group posts target the whole group or **roles**, never people | `.agent/specs/2026-10-03-modbot-posts-design.md:71,177-180` |
| At-most-once sending patterns (claim, clear refusal = failed, unclear = check, never resent) | posts design §4.2 (lines 138-176) |
| Audit: facts are typed constants with a visibility category and a subject kind | `FactType.cs`; `src/Modbot.Api/Features/Audit/AuditVisibility.cs:438`; `FactSubjects.cs:169` |

## 3. Design

### 3.1 First cut: which actions

| Action | In first cut | Why |
|---|---|---|
| **Give a group role** to everyone in the list | Yes | One existing, already rate-limited gate call per person |
| **Take a group role** from everyone in the list | Yes | Same call, same lane |
| **Message on Discord** (direct message, one per person with a linked Discord account) | Yes, behind the owner's answer (Q1) | What the issue asks for; the only way to reach people |
| **Group post "to a list"** | **No** (Decided) | A VRChat post can only go to the group or to roles, not to named people. The honest equivalent is: give the list a role, then post to that role from Marketing. Not a new endpoint, so no new limit to ask about |
| Kick, ban, invite | No | Not asked; M4 §2 treats them as later work. The run engine is built generic so they can join |

Discord roles for a list already exist (roles from lists). They are not touched.

### 3.2 Names (plain words)

- The thing: a **run** ("Run on a list"). Never "job", "batch" or "campaign".
- Actions: **Message**, **Give role**, **Take role**.
- States: **Preview**, **Waiting**, **Running**, **Stopped**, **Done**, **Failed**.
- Per person: **Waiting**, **Done**, **Skipped** (with a short reason: "No Discord link", "Messages closed", "Already has the role", "Not in the group any more"), **Failed**.
- Button words: **Run**, **Stop**, **Try the rest** (restart after a stop).

### 3.3 Preview, then confirm

1. The moderator picks an action on the list's page. The page asks the server to **make a run in Preview**. This works the list out afresh with `PeopleAsync` and **freezes the people** into the run (a copy of the keys, not the rule). The list may change next minute; the run does what the screen showed.
2. The Preview shows count, a page of names, and for each name whether they will be skipped and why (no Discord link, already has the role). The moderator can untick people. The count of "will act on" is shown.
3. **Confirm** is a separate request. It is refused unless the run's Preview was read by the same user in this session (a `previewed_at` stamp set by reading the people page, M7 §3's rule quoted in lists design §8). Above 20 people the moderator **types the count**; below that a click is enough (M4 §5).
4. A run that is polled counts ("about 312") is refused: only exact rules can be run. If the list's answer is not exact, say so in words and do not offer Run.
5. Confirm is the only thing that starts work. Making a run in Preview does nothing outside Modbot.

### 3.4 Cap per run

| Setting | Default | Notes |
|---|---|---|
| Most people in one run | **100** | Settings, per deployment; a group owner may raise to 1,000 or lower. A list bigger than the cap is refused at Preview with the number ("This list has 312 people; a run takes at most 100"), never silently cut |
| Message runs | **50** | Lower, because of Discord (section 6). Same setting, own number |
| Runs at once | **1 per group** | A second Run waits behind the first; shown in the list |
| Messages in one day | **200** (all runs) | Counted from the facts; stops further message runs for the day |

Settings sit with the existing roles-from-lists switch style: a **switch off by default** ("Act on lists"), and a preview that must be read. Off means the buttons are absent and the API refuses.

### 3.5 How a long run is queued and shown

- **Table `list_run`** (one row per run: id, list id, list name copy, action, role id or message text, status, created_by, counts, `previewed_at`, `confirmed_at`, `stopped_at`, `stop_reason`, version) and **`list_run_person`** (run id, person key: VRChat user id and/or Discord user id, state, reason, finished_at). People are frozen at Preview.
- **One background loop** (a sibling of `PostDiscordService`, shape per posts design §4.2) takes the oldest Running run per group and does **one person per tick**:
  - Give/Take role: `GroupRoles.GiveAsync/TakeAsync` at **Background** priority through `IVRChatGate`. The gate sets the pace (`ModerationWrite`, 0.3 req/s hard max, `RateLimitOptions.cs:418`); the loop never adds its own faster clock. A run of 100 takes minutes; the screen says "about N minutes left" from the gate's own rate, not a guess.
  - Message: `SendDirectMessageAsync`, one every **10 seconds** (a plain constant in the run service, placeholder; see section 6), claim first then send, never twice (`EventAlertMessages.cs:389` pattern). Unclear answer (timeout, 5xx) = **Failed, not resent** (a DM cannot be looked up afterwards the way a channel post can).
- **Shown**: the list page has a **Runs** tab: one line per run (action, who started it, count done / total, state). Opening a run shows the people with their state, a progress bar, **Stop**. Progress arrives over the existing live-update channel (`.agent/specs/2026-09-16-live-updates-design.md`), not polling, if the builder confirms it fits; otherwise a 5 second refresh.
- Survives restart: state is in the table; a person left in "Sending" for 2 minutes after a restart is marked **Failed, may have gone** and never resent (posts design §4.2 item 8).

### 3.6 Stop button

**Stop** sets the run to Stopped. The loop checks before every person; the person in flight finishes. The run keeps who was done, skipped, failed and still waiting. **Try the rest** makes a new run from only the waiting people (Preview again, so a changed world is looked at). Stop needs `BulkAction` (the starter can always stop their own run).

### 3.7 What happens on a cold stop (a 429)

- The gate returns its cold-stop answer; **the run is never retried** (standing rule). The loop marks the run **Stopped**, reason "VRChat asked Modbot to slow down", leaves every waiting person Waiting, and writes the stop fact. It does **not** restart by itself and does not resume when the cold stop clears: a person presses **Try the rest** after looking. (Roles from lists makes the same choice with its brake, ListRoleSync remarks.)
- A cold stop on `ModerationWrite` stops only that class (RateLimitOptions comment line ~427), so a ban someone presses still has its own lane; but the run's cold stop also blocks that moderator's role button for the window. The run sets the lane back-pressure honestly in the progress line.
- Discord rate limit (429 from Discord on a DM): the gateway call returns a refusal, the run pauses the message action for that run: Stopped, same wording ("Discord asked Modbot to slow down"), people Waiting.
- 403 on a role change (no permission in the group, role above Modbot's): the person is **Failed** with VRChat's words; three failures in a row stop the run ("Stopped after 3 failures") so a wrong role never runs 100 times.
- Discord DM refused because the person has messages closed: **Skipped, "Messages closed"**, not a failure, does not count toward the three.

### 3.8 What the audit log records

New facts (operational log, moderation retention, subject = the list, like `ListExported`; added in `FactType.cs`, `AuditVisibility.cs`, `FactSubjects.cs` together):

| Fact | When | Payload |
|---|---|---|
| `modbot.list.run.start` | Confirm | action, list name, number of people, number skipped at Preview, role id/name or "message", the message **text hash and length, not the text** (see Q4), who confirmed |
| `modbot.list.run.stop` | Stopped by a person or by the run | reason, done/skipped/failed/waiting counts |
| `modbot.list.run.finish` | Last person | the same counts |
| Per person role change | Each give/take | the existing `GroupRoleGiven` / `GroupRoleTaken` facts (the API endpoint writes them at `GroupMemberRoleEndpoints.cs:167`), with the run id added to the payload so "undo that" and "who did this" find the run |
| Per person message | Each message sent | `modbot.list.run.message` with the person's key and outcome; **not the text** |

The run's own tables (`list_run_person`) are the per-person record of the run; the facts are the tamper-evident trail. A single **reversal handle**: for Give role, a **Take it back** button creates a new Take role run from the people who were Done (M4 §5 "a single reversal handle"); messages cannot be unsent and say so by having no such button.

### 3.9 Permission

| Action | Needs |
|---|---|
| See a list, its Runs tab, make a Preview | what seeing a list needs (See members + See profiles) **and** `BulkAction` |
| Confirm a role run | `BulkAction` + the role permission the single-person button needs (check `GroupMemberRoleEndpoints.cs:45-110` for the exact flag) |
| Confirm a message run | `BulkAction` + a new **Message lists** permission (Q3) |
| Stop | the starter, or `BulkAction` |
| Settings switch and caps | the settings permission owners already use for roles from lists |

`BulkAction` is renamed from "Does nothing." to a real description in `PermissionCatalog.cs:52`. It is not in the built-in Moderator role; Administrator holds it (as `ManageLists`). Existing roles that have it set today get no surprise, because the switch is off by default.

## 4. Steps (one builder run each, one layer each)

Pushing is to `staging`. Builders check it compiles and write tests; they do not run suites or watch CI (CLAUDE.md).

1. **Data layer.** Migrations and entities: `list_run`, `list_run_person`, settings columns (switch, caps), new fact types with audit visibility and subject kind. **Check:** `dotnet build -c Release`; `dotnet ef migrations has-pending-model-changes` clean; a test that every new fact type has a visibility and a subject (the existing completeness test fails otherwise). Written, not run: data tests.
2. **Core run service.** In `Modbot.Analytics/Lists` (next to `ListRolePlanner`): make a Preview (freeze people from `PeopleAsync`, mark skips), caps and daily message counting, the confirm rules (preview read, typed count above 20, exact-lists only, one run at a time per group), state machine, Stop, Try the rest, the 3-failure rule. No sending yet. **Check:** build; unit tests written for every refusal and state change; the clock is `IModbotClock`.
3. **Role runner.** Background loop that takes a Running Give/Take run and calls `GroupRoles` at Background priority through the gate, handles cold stop, 403, already-has-it skip, restart recovery, facts. **Check:** build; tests with a fake gate (cold stop leaves the people Waiting and writes the stop fact; no retry on 429); grep shows no `new` VRChat client and only `WithHttpInfoAsync` calls.
4. **Message runner.** Discord loop: claim, `SendDirectMessageAsync`, outcomes (sent, closed, refused, unclear = failed not resent), a 10 second gap, Discord rate refusal stops the run, daily cap. **Check:** build; tests with a fake messenger for each outcome; no message text in any fact payload.
5. **API.** Endpoints under `/api/lists/{id}/runs`: make Preview, read its people (stamps `previewed_at`), untick, confirm, stop, try the rest, list runs, read one run; permissions of 3.9; OpenAPI regenerated into `docs/openapi/modbot.json`. **Check:** build; permission tests written (each action refused without its flag); the Preview of a polled list is refused with words.
6. **Web.** On the Lists page: an action menu (Message, Give role, Take role), the Preview dialog (count, page of names with skip reasons, untick, type-the-count box above 20, Run), the **Runs** tab with progress and Stop and Try the rest. **No explanatory text** (CLAUDE.md): names only, errors say what failed. Link-preview tags unchanged (no new page; the app names the product only). **Check:** web typecheck, lint, build; UI board states for Preview, Running, Stopped; a screenshot on localhost with the signed-in test account (CLAUDE.md "Localhost sign-in").
7. **Settings and Health.** The "Act on lists" switch and caps in Settings; a Health line when a run is stopped; the Now page shows a stopped run waiting for a person. **Check:** build; web checks; switch off hides the buttons and the API refuses.
8. **Docs.** Section 6 below. **Check:** docs build; every new page is linked from its overview.
9. **Testing pass** (a separate tester on Sonnet, per CLAUDE.md): run every suite and web check, a local end-to-end with a throwaway group and a test Discord server (a Give role run of 3 people, a cold-stop simulation, a Stop, a message run to the test account only), fix, take CI green on master.

Steps 3 and 4 are independent after 2 and can be built in either order or in parallel worktrees. If Q1 is answered "no direct messages", step 4 and the message parts of 5-7 drop out.

## 5. Decided

1. **The first cut is Give role, Take role and Discord message.** Not group post, not kick/ban/invite.
2. **A group post cannot go to a list's people** (VRChat posts target the group or roles). The answer to the issue's "group post" is: give the list a role (this plan), then post to the role from Marketing. No new VRChat endpoint, so no new rate limit question.
3. **People are frozen at Preview**; the run does what the screen showed.
4. **Only exact lists** can be run. A list whose answer is polled is refused in words.
5. **Preview must have been read** by the confirming user; **type the count above 20 people**.
6. **Caps:** 100 people a run (50 for messages), one run at a time per group, 200 messages a day. All changeable in Settings.
7. **A switch, off by default**, like roles from lists.
8. **Never retry a 429.** A cold stop stops the run; a person presses Try the rest.
9. **No message text in the audit log**, only a hash and length; text lives on the run row, readable by the people who may see the run.
10. **Three failures in a row stop a run**; "Messages closed" is a skip, not a failure.
11. **Role calls go through `GroupRoles` at Background priority**; no new VRChat endpoint, so the standing §4.3.4 rule is met by reusing `ModerationWrite`.
12. **Reversal handle:** Give role runs get a "Take it back" run. Messages have none.
13. **`BulkAction` is the permission** (the existing flag, no new bit for roles). Plain words: the run, the Preview.

## 6. Risks

| Risk | What to do |
|---|---|
| **Discord DM spam rules.** Discord treats unsolicited bulk DMs from a bot as abuse; the bot can be flagged or the account banned, which takes down every other feature (roles, tickets, alerts). Lists design §8 and giveaways §9 refused DMs for exactly this | Q1. If yes: only people who joined the same server as the bot (a DM from a shared server is allowed), 50 a run, 10 s apart, 200 a day, the message must name the group, text is a typed message not a template, no links by default, "Messages closed" never retried, stop on the first Discord rate refusal. Keep a human-readable line on the run page that the sender is responsible for the text |
| **Wrong people.** A list's rule changed an hour ago | Frozen Preview, typed count, caps, run page names the list as it was |
| **Wrong role (too powerful).** Give role to 100 people | The roles-from-lists pairing rules (design §4) already say which roles may be paired; reuse that check so Owner-level and "everyone"-style roles are refused. Builder step 2 confirms the check is reusable |
| **VRChat placeholder limits.** `ModerationWrite` at 0.3 req/s is *not measured* (foundation §4.3.4; `GroupRoles.cs` remarks). 100 people at that rate is about 5.5 minutes, but a real limit may be lower | The gate paces; the run is slow by design; **do not raise the number to speed it up**. A cold stop stops the run. If the owner wants a lane of its own for runs so a role run never blocks a moderator's ban, that is a new lane and needs the owner's number (Q5). New endpoint: none |
| **Blocking a moderator's own ban** | Background priority and the interactive backstop (`RateLimitOptions.cs:418-422`) leave room for a person; Q5 asks about a separate lane |
| **Someone left the group mid-run** | The call fails (404/400): **Skipped, "Not in the group any more"**, not a failure |
| **Restart mid-run** | State in the table; "Sending" for 2 minutes becomes Failed, may have gone, never resent |
| **Privacy: message text and who got it** | Text kept on the run row only; people sees only by `ViewMembers` + `ViewProfile` + `BulkAction`; docs say messages are not retracted; purge rules (the person purge) must clear `list_run_person` rows for that person. Builder step 1 adds that to purge and the docs page for purge |
| **The list is exported before and after** | No change; export stays as it is |
| **Test cost** | Tests are written in steps, run once in the testing pass |

## 7. Docs to update

| File | Change |
|---|---|
| `docs/content/docs/moderation/lists.mdx` | New section "Message or act on a list": the three actions, the Preview, caps, Stop, what is recorded; remove the "does not act" line |
| `docs/content/docs/moderation/list-runs.mdx` (new) | Own page for runs: who can, the switch, caps, the cold stop, what a message looks like to a member, how to take back a role. Add to `docs/content/docs/moderation/meta.json` after `lists` and to the moderation `index.mdx` overview |
| `docs/content/docs/not-built-yet.mdx:18` | **Remove** the "Acting on many people at once" item (the bullet), in the same change as the permission being given a real job. If kick/ban are not part of it, add one line: "**Banning or kicking a list.** Roles and messages only." |
| `docs/content/docs/accounts/roles-and-permissions.mdx:419-423` | "Act on many at once": say what it opens (runs on lists), drop "Reserved: nothing in Modbot uses this yet." Add the new Message lists permission if Q3 chooses it |
| `docs/content/docs/moderation/members-and-bans.mdx:14` | Remove "neither does Act on many" |
| `docs/content/docs/moderation/audit-log.mdx` | The new facts |
| `docs/content/docs/moderation/purge.mdx` | Run people rows are cleared |
| `docs/content/docs/moderation/giveaways.mdx` | If DMs are allowed, say a winner's DM is a list run the organiser starts, never automatic |
| `docs/content/docs/index.mdx` | Name it in the moderation paragraph (it is a main feature) |
| `docs/content/docs/privacy.mdx` | What leaves the server: a message text to Discord; the people are known to Discord already |
| `.agent/specs/2026-10-01-lists-design.md` §8 | Mark Announce and Bulk targeting as built, point to a new spec; and a new spec `.agent/specs/2026-12-05-list-runs-design.md` written from this plan on step 2 |
| `docs/openapi/modbot.json` | Regenerated by the API step |

## 8. Open questions for the owner

**Q1. May Modbot send direct messages to a list?** Background: lists design §8 (2026-10-01) and giveaways §9 refused it; a bot that DMs people looks like the scams that do, and Discord can flag the bot account, which would take its roles, tickets and alerts down with it.
- A. **Yes, with the limits above** (50 a run, 10 s apart, 200 a day, shared-server only, one run at a time).
- B. **No DMs; post once in a channel and mention up to 50 people from the list** (no DM risk; people are pinged in public; a second post for each 50).
- C. **Neither; roles only.** Message left as it is.
- **Recommend A**, but with the message permission in Q3 so only trusted staff can start a message run.

**Q2. Is "give a group role" enough for "group post to a list"?** Background: VRChat posts take a group or roles, not people.
- A. **Yes**: give the list a role, post to that role (recommended; nothing new from VRChat).
- B. **Also build a one-click "post to the role this list gave"** later on Marketing.
- **Recommend A.**

**Q3. Which permission starts a message run?**
- A. `BulkAction` alone.
- B. `BulkAction` plus a **new** "Message lists" permission (a new bit, not given to any built-in role but Administrator).
- **Recommend B**: a message reaches outside Modbot and cannot be taken back.

**Q4. May the message text be kept in the audit log?**
- A. Only a hash and length in the log; the text on the run row (recommended; the log never holds what people wrote, as the export never holds the people).
- B. The full text in the log.
- **Recommend A.**

**Q5. Give runs their own VRChat lane?** Background: runs share `ModerationWrite` (0.3 req/s, **not measured**) with a moderator's own button; a run would slow it. A new lane means a new number I may not guess (§4.3.4).
- A. **Share the lane** (Background priority yields to Interactive); no new number.
- B. **A new lane** (give me a number; the cautious placeholder would be one per 10 s, marked NOT MEASURED in `RateLimitOptions.cs`).
- **Recommend A**; revisit only if a moderator reports waiting.

**Q6. Caps.** 100 people a run, 50 for messages, 200 messages a day: keep, or change?
- A. Keep (recommended for the first release). B. Give numbers.

## 9. Assumptions checked

Assumptions checked: `BulkAction` does nothing today (`ModbotPermissions.cs:53`, `PermissionCatalog.cs:52`, not-built-yet.mdx:18); the list checker returns the same people the page shows and carries an exact/polled flag (lists design §2, §5, §8); `GroupRoles.GiveAsync/TakeAsync` exist and use `ModerationWrite` through the gate (`GroupRoles.cs:38-55`, `RateLimitOptions.cs:418`); there is no VRChat way to post to named people (posts design `:71,177-180`); DMs exist as `SendDirectMessageAsync` with a closed-DMs outcome (`IDiscordMessenger.cs:19`, `EventAlertMessages.cs:389-428`). Not checked: whether the live-updates channel can carry run progress (step 6 checks it), the exact role-change permission flag the single-person endpoint requires (step 5 reads `GroupMemberRoleEndpoints.cs:45-110`), whether the roles-from-lists "which roles may be paired" check can be reused for VRChat roles (step 2 confirms), whether Discord accepts a DM only through a shared server in this bot's setup (step 4 checks with the test server), and any real VRChat limit (none measured).
