# Automatic actions name their rule (GitHub issue #8, related #4)

Status: plan, not built. Written 2026-12-05 on staging. No code changed.

## Goal

When Modbot acts on its own, the audit log entry says which feature did it and which rule, and the owner can filter by both.

1. Every entry an automatic feature causes carries **Caused by**: a feature (AutoMod, Automatic roles, Role sync, ...) and the rule's name.
2. That includes VRChat's and Discord's own entries for the same act. In #4 the owner saw VRChat's "role given / role taken" rows, whose actor is just Modbot's account. Those rows are the ones that must say why.
3. The entry shows it, and the audit log can filter on it (feature, then rule).
4. Old entries show it too wherever Modbot has the evidence. Nothing is invented where it has none.

Not a goal: finding out why #4's role was taken (a read-only look at the live log, separate). This plan only closes the gap #4 names, "the row cannot say which feature and rule".

## What exists today

The audit log is a query over the fact table `modbot_event` (`ModbotEvent`, src/Modbot.Core/Data/Entities/ModbotEvent.cs:23). There is no second audit system (FactEnums.cs:57-62; spec 5.9).

**What "source" holds.** `FactSource` (FactEnums.cs:30-): `AuditLog` (VRChat's own log), `SyncDiff`, `Companion`, `Discord`, `Manual`, `Modbot`, `Import`. Everything Modbot does on its own is `Source = Modbot` with no actor, so "source" only says "Modbot did it". The sources filter is `AuditQuery.Filtered` (AuditQuery.cs:395-417).

**Where the rule lives today: only in each fact's free-form payload, and unevenly.**
- Automatic roles writes `ruleId` and `ruleName` (AutomaticRoleGiver.cs:293-307). `ruleName` is null for an unnamed rule (`AutomaticRole.Name` is optional, AutomaticRole.cs:23). The take sentence drops the rule and prints only the reason (factSentence.tsx:2078-2082).
- AutoMod writes `ruleId`/`ruleName` on flags (ModerationEngine.cs:1138-1169) and a `rules[]` array on actions (ModerationEngine.cs:1171-1225, one action can be asked for by several rules).
- List roles writes `listRoleId`, `listName`, `roleName` (ListRoleSync.cs:326-335). Role sync writes `pairId` and role names (RoleSync.cs:424-435). Staff roles writes `mappingId` (StaffRoleSync.cs:370-380).
- Join gate writes `by` and a few settings values, no rule (JoinGate.cs:502, 1226, 1236).
- **Supporters write no audit fact at all.** SupporterRoles.cs gives and takes VRChat roles (lines 317, 406, 424) and Discord roles (356, 375) and writes nothing to `IFactWriter` (the file never uses it). Only VRChat's/Discord's own entry exists, with no cause.

**The row the owner actually reads.** VRChat's audit log reports the same role change as `vrchat.group.role.assign` or `.unassign` (FactType.cs:65-66), written by `GroupAuditLogSync` (GroupAuditLogSync.cs:603) from `AuditLogEntryMapper` (AuditLogEntryMapper.cs:95-120): `Source = AuditLog`, actor = the account the change was made with (Modbot's session account, `Settings.VRChatSessionUserId`, Settings.cs:63), subject = the person, payload `roleId`, `roleName` (AuditLogEntryMapper.cs:282-286). Discord's own log does the same with `discord.role.assign/unassign` (DiscordEventRecorder.cs:491, 714). **Neither carries a cause.**

**Linking exists for bans, kicks, timeouts, not for roles.** `LinkedActions.Pairs` (LinkedActions.cs:60-73) pairs VRChat's ban/kick with the AutoMod fact (`AutoModGroupBan`, `AutoModGroupRemove`, `AutoModTimeout`), written by `FactLinker` into the derived table `modbot_linked_fact` (LinkedFact.cs). Role facts are not in any pair, and could not be: Modbot's role fact has the Modbot account (or nothing) as subject, VRChat's has the VRChat person (`LinkedActions.CouldBeOneDecision`, LinkedActions.cs:119-136, needs the same subject).

**The precedent to copy.** `modbot_linked_fact` is a derived table beside the facts (facts are never updated, ModbotEvent.cs:11-14). It is written as each fact lands (FactWriter.cs:393), in either arrival order, redone by a safety net and a versioned rebuild in `ReviewJob` (ReviewJob.cs:87-94, `ReviewRunState.LinkVersion`, ReviewRunState.cs:32), and dropped with its partition (RetentionPruner.cs:134) and by the purge (UserPurger.cs:176). The audit page reads it (AuditQuery.cs:250, 409).

**The audit page and API.** `GET /api/audit` takes `type`, `source`, `actor`, `subject`, `q` and others (AuditLogEndpoints.cs:43-70); `GET /api/audit/filters` lists types, sources, actors (AuditLogEndpoints.cs:240-258). `AuditEntry` (AuditContracts.cs:143-173) has `Source`, `Data`, `Linked`, with no cause. The web filter bar is built in AuditLogList.tsx:353-420 (`Source`, `Type`, `Done by`, ...); the doc page `docs/content/docs/moderation/audit-log.mdx` has the filter table (line 190-215). The OpenAPI file is written by building `src/Modbot.Server` (docs/README.md:11, 41-47) and CI fails if stale.

### Every automatic writer found

"Rule" is what the owner configured that decided it. "Cause today" is what the fact carries now.

| # | Feature | Writes (file:line) | What it does on its own | Rule is | Cause today |
|---|---|---|---|---|---|
| 1 | Automatic roles | AutomaticRoleGiver.cs:293-321 (calls 227, 238); VRChat call :253-254; Discord :262-264 | gives/takes VRChat and Discord roles | `AutomaticRole` (Name optional) | `ruleId`, `ruleName` in payload; take sentence omits the name |
| 2 | AutoMod | ModerationEngine.cs:1107 (rule paused), 1138 (flag), 1223 (action); calls :968 delete, :977 timeout, :991 group ban, :1005 group remove | deletes messages, times out, bans/removes from the group | a term list or topic (has Name) | `ruleId`/`ruleName`, `rules[]` on actions |
| 3 | Role sync | RoleSync.cs:703 (via :445, 459 copy role/failed, :590 disagree); calls :391 Discord, :406-407 VRChat | keeps a VRChat role and a Discord role in step | `DiscordRolePair` (role names stored on the row, DiscordSync.cs:43-) | `pairId`, role names |
| 4 | Staff roles from Discord | StaffRoleSync.cs:659 (via :304 Modbot role changed, :392/:406 copy role to Discord, :552, :606); call :362 | gives Modbot roles from Discord roles, and back | `DiscordStaffRole` mapping (DiscordStaffRole.cs:31-) | `mappingId` |
| 5 | List roles | ListRoleSync.cs:372 (via :205 give/take, :286 stopped); call :176 | gives a Discord role to everyone in a list | `DiscordListRole` pairing (list + role) | `listRoleId`, `listName`, `roleName` |
| 6 | **Supporters** | **none** (calls at SupporterRoles.cs:317, 356, 375, 406, 424) | gives/takes a Discord and a VRChat role for a paid tier | `SupporterTier` (has Name, Supporter.cs:66-) | nothing; **no row at all** |
| 7 | Join gate | JoinGate.cs:1526-1546 (via :435 warned, :502 removed, :1226 let in, :1236 passed); role call :1097-1100 | gives the member role, removes members who did not finish | which step or time limit (no row) | none |
| 8 | Linked accounts role | LinkedRoles.cs:241 | gives/takes a Discord role for a linked VRChat account | the setting (no row) | `kind`, `roleId` |
| 9 | Role menus | RoleMenuPress.cs:225; call :180 | gives a role because the member pressed a menu | the menu | menu name in payload |
| 10 | Ban copy | BanSync.cs:695 (call :457-458); LinkedDiscordBans.cs:215 | copies a ban/unban to the other platform | none (a feature, no rule) | direction, cause in payload |
| 11 | VRChat's own entries | GroupAuditLogSync.cs:603; AuditLogEntryMapper.cs:113-114 | not a writer of ours: the reader. Its role rows (and ban/kick rows) are the ones the owner reads | the cause above | **none** |
| 12 | Discord's own entries | DiscordEventRecorder.cs:491, 714 | same, for Discord | the cause above | **none** |

Looked at and left out (they do not change a person's standing or role on their own): GroupAutoInvites.cs:319, CalendarInvites.cs:298, SmartWelcome.cs:396, LinkPrompt.cs:194, LinkNudges.cs:225, VerifyCommand.cs:233, DiscordAgeActions.cs:94, DiscordPermissionWatch.cs:239, the Bluesky/post/giveaway/alert writers (Modbot.Api/Features/Posts, Modbot.AI/Alerts, ...). Age check gives a role only when a person pressed it (AgeCheck.cs:74, `CheckerId`), so it is a person's action, not automatic.

**Timing fact that shapes the matching.** The role writers stamp the fact with the time the pass started, not the time of the call (AutomaticRoleGiver.cs:124 `var now`, passed to every fact), and a pass paces role changes through the gate. So a Modbot role fact and VRChat's entry for it can be minutes apart, not seconds. The ten-second link window (LinkedActions.cs:35-ish `Window`) cannot be reused for roles.

## Design

### Decided

- **Plain words.** Name: **cause**. Table `modbot_fact_cause`, entity `FactCause`, API field `causedBy`, filters `causedBy` and `rule`, label in the UI "Caused by" and "Rule". No "provenance", "attribution", "origin".
- **A derived table, not a payload key and not new columns on `modbot_event`.** Same reasons the linked-fact table exists: facts are never updated; VRChat's own entries arrive after the Modbot fact and must be stamped without touching them; a table is rebuilt for old history with no rewrite of 100k+ rows in a partitioned table; filter is a plain index. Payloads keep their `ruleId`/`ruleName` as they are (no rename, no rewrite).
- **Row shape.** One row per (fact, feature, rule): `fact_id`, `occurred_at` (the fact's, because the table is partitioned by it, as `modbot_linked_fact` does), `feature` (text key), `rule_id` (text, `''` when the feature has no rule; text because a gate step or setting has no Guid and ids are opaque), `rule_name` (text snapshot at the time), `found_at`. Primary key (`fact_id`, `occurred_at`, `feature`, `rule_id`), so an AutoMod action asked for by two rules has two rows. Indexes: (`feature`, `rule_id`, `occurred_at` desc) and (`fact_id`, `occurred_at`).
- **Feature keys** (stable, lower-case, never renamed; labels may change): `automod`, `automatic-roles`, `role-sync`, `staff-roles`, `list-roles`, `supporters`, `join-gate`, `linked-roles`, `role-menus`, `ban-copy`. Labels follow the page titles in the docs (AutoMod, Automatic roles, Role sync, Staff roles, Roles from lists, Supporters, Join gate, Linked accounts, Role menus, Copied bans).
- **How a writer says it.** `FactRecord` gets an optional `CausedBy` (list of `CauseRef(feature, ruleId, ruleName)`). `FactWriter.InsertAsync` writes the rows in the same call, inside the try/catch the linker uses (FactWriter.cs:388-401): a failure to write a cause row loses nothing else. Nothing reads the clock: `found_at` comes from `IModbotClock`.
- **What a rule is called.** Computed by the writer from the row it has at that moment, stored as the snapshot: automatic roles = the rule's Name, else "Rule for <role name>"; AutoMod = list/topic Name; role sync = "<VRChat role> and <Discord role>"; staff roles = "<Discord role> gives <Modbot role>"; list roles = "<list name> gives <role name>"; supporters = tier Name; join gate = the step ("Time limit", "Steps done"); role menus = menu name; linked accounts and ban copy = no rule (feature only, `rule_id = ''`).
- **When a rule is later renamed or deleted.** The entry shows the rule's current name when the rule still exists (looked up once per page by feature and rule id, as `AuditQuery` already does for names), else the name saved with the entry, followed by "(deleted)". The filter works on the rule id, so a rename never breaks a saved filter. A deleted rule stays filterable: the "Caused by" chip on an entry sets the filter to that feature and rule, so it needs no list entry.
- **How old entries show.** No fact is rewritten. `FactCauser.RebuildAsync` (mirror of `FactLinker.RebuildAsync`, FactLinker.cs:121-133) reads old Modbot facts and fills cause rows from their payloads (ruleId/ruleName, pairId, listRoleId, mappingId, ...), then runs the matcher below for VRChat's and Discord's own role entries and ban/kick entries. A rebuild runs once per deployment, driven by a version number. What cannot be proved stays blank: an old VRChat role entry with no Modbot fact behind it (every supporter change before this ships, a person's own change) shows no "Caused by". It is never guessed from the actor alone.
- **Matching VRChat's and Discord's own entries to the Modbot fact behind them** (`FactCauseMatcher`, in Modbot.Analytics/Facts):
  - Role entries: VRChat `vrchat.group.role.assign/unassign` (and Discord `discord.role.assign/unassign`, source `Discord`, never `SyncDiff`: a window never matches, same rule as links, LinkedActions.cs:113-115) match a Modbot cause fact of the same platform, person, role id and direction. Direction: give types pair with assign, take types with unassign.
  - VRChat entries only when the actor is Modbot's own account (`Settings.VRChatSessionUserId`). For Discord no actor check (Modbot's bot id lives only in the gateway, `IDiscordGateway.BotUserId`, IDiscordGateway.cs:992, not in storage); person + role + direction + window is specific enough, and a person who also did the same change by hand in the same minutes is the named risk below.
  - Window: **10 minutes either side**, because the Modbot fact carries the pass start time. One-to-one, nearest in time first, so give-then-take of one role on one person (the #4 case: given, taken 53 minutes later) never mixes up, and two real changes never share one cause.
  - Ban/kick/timeout entries: no new matching. When `FactLinker` has already tied VRChat's/Discord's main entry to the AutoMod follower (LinkedActions.cs:60-73), the main entry copies the follower's cause rows. Done in the matcher, after the link lands.
  - Out of order: runs both ways, like `FactLinker.LinkAsync` (FactLinker.cs:49-70): when the Modbot fact lands it looks for waiting VRChat/Discord entries, and when VRChat's/Discord's entry lands it looks for the Modbot fact. A safety net reruns on new facts inside the existing review run, with a `cause_version` beside `link_version`.
- **Supporters get audit rows.** New fact types `modbot.supporter.role.give` and `modbot.supporter.role.take` (subject: the Discord account, platform and role in the payload, tier in `rule`), same shape as list roles (FactType.cs:1005-1010 area). Moderation retention (default, FactRetention.cs unmapped falls to Moderation). Nothing is written for a call that failed (as automatic roles does, AutomaticRoleGiver.cs:244-245).
- **API.** `AuditEntry` gets `causedBy`: `[{ feature, featureLabel, ruleId, ruleName, ruleDeleted }]` (empty array when none; a list because AutoMod can have several). `GET /api/audit` gets `causedBy` (feature keys, repeatable, "is any of" like `source`) and `rule` (rule ids, repeatable); `notCausedBy` not added (the filter bar's "is not" is client-side negation like `source`; follow what `source` does). `GET /api/audit/filters` gets `causes`: for each feature the caller can see rows for, its label and its current rules `[{ id, name }]`. Permission: cause rows are readable with the entry. They follow `AuditVisibility` (the entry's type decides), no new permission. Rule names in a filter list are the same names the owner configured, no secrets. A feature key unknown to this build is dropped, not refused (same rule as `ParseEnums`, AuditLogEndpoints.cs:300-312).
- **UI.** An entry shows one small chip: feature label and rule name ("Automatic roles · Moderators need clips"), "(deleted)" after a gone rule. Clicking it sets the Caused by (and Rule) filter. In the entry's detail the same two values sit in the facts list. No sentence, hint or caption (CLAUDE.md "UI text"). The filter bar gets two properties: **Caused by** (choice of features, multi, negatable) and **Rule** (choice, rules grouped under their feature, shown only after a feature is picked or from the chip). Also: the take sentence for automatic roles names the rule like the give sentence does (factSentence.tsx:2078-2082).
- **Retention and purge.** Cause rows are dropped with the partition they belong to (add to RetentionPruner.cs near :134) and by the person purge (UserPurger.cs near :176), like `modbot_linked_fact`. Data-retention docs get one line.
- **Demo mode.** `Modbot.Demo/DemoHistory.cs` writes Modbot facts (lines 584-627); it gets cause refs on its role facts so the demo shows the chip. Small, last in step 6.

### Out of scope here

- Diagnosing why #4's role was taken. After this ships, one click on the row answers it for anything new.
- Naming VRChat roles in automatic-role facts (the payload has `roleName` only for Discord roles, AutomaticRoleGiver.cs:300). The chip shows the rule, not the role, so it does not need it.
- A "caused by" for manual actions. They already carry an actor.

## Steps (one builder run each)

Each step ends with `dotnet build -c Release`, the web steps with typecheck, lint and build, a model step with `dotnet ef migrations has-pending-model-changes`. Tests are written and not run (CLAUDE.md "Tests and CI come at the end"); each builder lists what it wrote. Push to staging only. Steps 2-5 can run in any order after step 1; step 6 needs 1; steps 7-8 need 1 and are best after 6.

**Step 1: The cause table and how a writer says it** (data layer).
Files: Modbot.Core/Data/Entities/FactCause.cs, `CauseFeatures.cs` (keys and labels), ModbotContext.cs, new migration, Modbot.Analytics/Facts/FactRecord.cs (add `CausedBy`, `CauseRef`), FactWriter.cs, RetentionPruner.cs, UserPurger.cs, Modbot.Core.Tests/Modbot.Analytics.Tests for write and prune. About 9 files.
Does: entity and migration (no change to `modbot_event`); `FactWriter.InsertAsync` writes cause rows after the fact, in a try/catch that drops only the cause rows on failure; the dedup path (`FactDeduplication.AppliesTo`, IFactWriter.cs:65, companion only) never writes causes; prune and purge delete cause rows.
Acceptance: build passes; `has-pending-model-changes` clean; test: a fact with two `CauseRef`s gives two rows, a fact with none gives none, a fact whose cause insert is forced to fail is still written; test: dropping a partition removes its cause rows; the purge removes them. Migration applies to an existing database with facts (run on the local Docker stack's database, report row counts unchanged).

**Step 2: Automatic roles and AutoMod say their rule** (writers A).
Files: AutomaticRoleGiver.cs, ModerationEngine.cs, tests in Modbot.Api.Tests and Modbot.Moderation.Tests. 4-5 files.
Does: `CausedBy` on automatic role give/take (rule id = `AutomaticRole.Id`, name per "What a rule is called"; for a take, the rule that gave it, `open?.RuleId`, AutomaticRoleGiver.cs:210-212; if that rule was deleted, saved name from the grant); on AutoMod flag and action facts (one `CauseRef` per rule in `rules[]`) and the rule-paused fact. Also set the role fact's time from after the call instead of pass start only if that is a one-line change; otherwise leave it (the matcher window already covers it).
Acceptance: unit tests for the name fallback and for a two-rule AutoMod action; on the local stack with a test rule, the two new fact kinds have cause rows (query `modbot_fact_cause`).

**Step 3: Role sync, staff roles, list roles, linked accounts, role menus say their rule** (writers B).
Files: RoleSync.cs, StaffRoleSync.cs, ListRoleSync.cs, LinkedRoles.cs, RoleMenuPress.cs, one shared naming helper, tests in Modbot.Discord.Tests. 8 files.
Does: `CausedBy` on every give/take/copy fact these write (the success rows only; `CopyFailed`, disagree and stopped rows get the cause too since they are about the same rule, but no matching is done for them).
Acceptance: tests per feature that the cause has the right feature key, id and name; a copy toward VRChat and one toward Discord both carry it.

**Step 4: Supporters get audit rows** (writer C, new fact types).
Files: FactType.cs, FactLabels.cs, AuditVisibility.cs, FactSubjects.cs (if the table needs the new types), AuditSentence.cs (server sentence), SupporterRoles.cs, tests. About 7 files.
Does: `modbot.supporter.role.give/take` written after each successful VRChat or Discord role call (SupporterRoles.cs:317, 356, 375, 406, 424), cause = `supporters` + tier name. Payload: platform, role id, role name when known, tier id, the VRChat id for a VRChat role, never a name that is not already stored (same rule as list roles, FactType.cs:1005-1010 comment).
Acceptance: tests with a fake gateway and fake VRChat actions for give, take, a refused call (no row), the owner skipped (no row). Labels and category present (a test that every FactType has a label already exists in the suite; run it by name if it exists, else write one).

**Step 5: Join gate and copied bans say their feature** (writers D).
Files: JoinGate.cs, BanSync.cs, LinkedDiscordBans.cs, tests. 4-5 files.
Does: gate passed / let in / removed / warned carry `join-gate` with the step as rule ("Time limit" for a removal after the minutes, "Steps done" for a pass). Gate facts with a person behind them (`actor` set, Source Manual, JoinGate.cs:1542) get no cause. Ban copy carries `ban-copy` with no rule.
Acceptance: tests for the pass, the removal and a manual let-in (no cause).

**Step 6: VRChat's and Discord's own entries get the cause** (matcher and backfill).
Files: Modbot.Analytics/Facts/FactCauseMatcher.cs, FactCauser.cs (link-in-either-order, relink, rebuild, version), FactWriter.cs (call after insert, beside `FactLinker.LinkAsync`), ReviewJob.cs, ReviewRunState.cs + migration (`cause_version`), DemoHistory.cs, tests. About 9 files.
Does: the matching rules from Design; payload-based backfill of old Modbot facts; a rebuild keyed on `cause_version` run by the review job once per deployment; the VRChat session user id read from settings (not hard-coded).
Acceptance (all as tests with fixtures, no live data): give then take of one role to one person 53 minutes apart each match their own Modbot fact; two gives 3 minutes apart on two people do not cross; VRChat entry arriving before the Modbot fact and after it both match; an assign by another actor does not match; a `SyncDiff` entry never matches; an AutoMod ban main entry copies the cause of its follower; the rebuild run twice gives the same rows; an old fact with a payload `ruleName` gets its row. On the local stack, no live VRChat: replay fixtures through `GroupAuditLogSync` to check end to end.

**Step 7: API** (one layer).
Files: AuditContracts.cs (`AuditCause`, `AuditEntry.CausedBy`, `AuditFilters.Causes`), AuditQuery.cs (filter, names pass), AuditLogEndpoints.cs, new AuditCauses.cs (read side and rule-name lookup per feature), docs/openapi/modbot.json (regenerated by build), tests in Modbot.Api.Tests. About 7 files.
Does: `causedBy` on `PageAsync`, `EntryAsync`, `AroundAsync` and the linked entries (same naming pass, no query per row: one query for the page's cause rows, one per feature for current rule names); the `causedBy` and `rule` filters as a `Where(Exists(...))` on the cause table, applied also to the linked-fact hiding rule (AuditQuery.cs:409-415) the same way `Sources` is; `causes` in the filters.
Acceptance: tests: filter by feature returns VRChat's role entry and the Modbot fact; filter by rule id survives a rename; a deleted rule returns `ruleDeleted: true` with the saved name; an entry the caller may not see stays hidden (type list still decides); regenerated OpenAPI committed; a page of 200 entries takes a fixed number of queries (assert the count).

**Step 8: Web** (one layer).
Files: src/lib/api.ts (types), components/audit/AuditLogList.tsx (chip on row and phone card, filter properties at :353-420), components/audit/EntryDetail.tsx, components/factSentence.tsx (take sentence names the rule; supporter give/take sentences), lib/filters.ts (the two new chip ids and the URL form), components/filters/FilterBar.tsx only if grouped options need it; web tests. About 8 files.
Acceptance: typecheck, lint, build pass; the chip shows on a row and on the phone width card; clicking it adds the chips and the list narrows (local stack with a seeded fact and cause row); the filter is in the page address and survives reload; a deleted rule shows "(deleted)"; a row with no cause shows no chip and no empty space; the filter bar still works with the other filters. Checked in a browser at desktop and phone width (the standing "check pages in a browser" step, by the end-to-end Sonnet agent, not by the feature builder).

**Step 9: Docs** (one layer).
Pages listed below, plus a short design spec. About 12 small edits. Acceptance: docs site builds; every link works; `not-built-yet.mdx` has no line to remove (checked: it does not list this).

## Risks

- **Wrong cause on a real change.** A person gives the same role to the same person within 10 minutes of a Modbot pass that also gave it. Nearest-first one-to-one limits it to one wrong chip, never a chain. For VRChat the actor check removes it (a person's own change has their account as actor, unless they used Modbot's session account). Mitigation: Discord matches are the only unguarded ones; if a wrong chip is ever reported, add the bot id to stored settings. Risk accepted.
- **Pass time is not call time** (AutomaticRoleGiver.cs:124). Covered by the 10-minute window; a pass longer than 10 minutes would leave later entries unmatched (blank, never wrong). The gate's role-change budget makes 20 changes per pass (SupporterRoles.cs:MaxChangesPerPass) the likely longest case; the builder checks the budget's pace in RateLimitOptions.cs and raises the window if 20 role changes take longer.
- **Facts are immutable but a cause row is written later.** Fine by design (linked table precedent). Anything that exports facts (API/webhooks/events stream, EventEnvelope.cs) will not carry `causedBy` unless added; not in this plan, noted in docs.
- **Table growth.** One small row per automatic fact; presence reports (the bulk of the log) never get one.
- **Migration on a live database.** New table and one new column on `modbot_review_run_state` only; `modbot_event` is untouched, so no partition work and no table rewrite.
- **Rebuild cost.** One read of old Modbot facts of about 25 types plus VRChat/Discord role entries; run inside the review job under its advisory lock (ReviewJob.cs:72), paged by id, not one transaction. The builder reports row counts and time on the local database.
- **Supporters change adds log rows.** New entries appear (Open question 2).
- **Names in a chip are text the owner typed** (a rule name): render as text, never as HTML, same as every other name on the page.
- **Shared checkout.** Other sessions are on staging; each step stages its own files by name.

## Docs to update

Every feature page that has automatic actions gets one line on what the entry shows, plus the audit log page.
- docs/content/docs/moderation/audit-log.mdx: a "Caused by" paragraph under "Reading a row" and two rows in the filter table (:190-215).
- docs/content/docs/moderation/automatic-roles.mdx, moderation/automod.mdx: where to see what a rule did, one click from the rule's entry.
- docs/content/docs/discord/role-and-ban-sync.mdx, staff-roles.mdx, roles-from-lists.mdx, join-gate.mdx, role-menus.mdx, account-links.mdx (linked accounts role).
- docs/content/docs/integrations/ko-fi.mdx, integrations/patreon.mdx: supporter role changes now appear in the audit log.
- docs/content/docs/self-hosting/data-retention.mdx: cause rows go with their facts.
- docs/content/docs/moderation/index.mdx: no new feature page; the audit log line stays. Introduction (docs/content/docs/index.mdx): no change (not a main feature of a section).
- API reference: regenerated from `docs/openapi/modbot.json`; add one line to docs/content/docs/api/conventions.mdx only if it lists the audit filters (builder checks).
- `.agent/specs/2026-12-05-automatic-actions-name-their-rule-design.md`: this plan's Design section promoted, so the reasoning (derived table, window, supporters) lives with the other specs.

## Assumptions checked:

- Audit log = query over `modbot_event`, no other table (FactEnums.cs:57-62, AuditQuery.cs:395) – read.
- Role writers use the pass start time, not the call time (AutomaticRoleGiver.cs:124, 201-204) – read.
- Supporters write no audit fact (SupporterRoles.cs, no `IFactWriter`; grep over Modbot.Discord/Supporters and Modbot.Api/Features/Supporters) – checked by search.
- VRChat's role entry has the person as subject, roleId in payload, actor from VRChat (AuditLogEntryMapper.cs:113-114, 282-286) – read. That the actor on real live rows is Modbot's session account is not checked on live data (read-only live look is #4's job).
- `modbot_linked_fact` precedent (written either order, versioned rebuild, pruned with partitions and purge) – read, FactLinker.cs, ReviewJob.cs:87-94, RetentionPruner.cs:134, UserPurger.cs:176.
- Not checked: the exact rate-limit pace of role changes (RateLimitOptions.cs not opened; step 6 builder checks it); live row counts; whether the web phone card in AuditLogList.tsx shares the chip code with the table row (read lines 340-420 only); Discord's audit log never carries Modbot's own `reason` text into a fact (DiscordEventRecorder.cs:455-495 read, no reason field).

## Open questions for the owner

**Q1. Which features in this build?**
Background: the issue names six (AutoMod, automatic roles, role sync, supporters, join gate, list roles). Staff roles, linked-account roles, role menus and copied bans change roles and bans the same way and cost one small step between them (steps 3 and 5).
- A: all ten features
- B: only the issue's six now, the rest later
Recommendation: A. The shared code is the same, and a log where half the automatic rows have a chip and half do not reads as broken.

**Q2. Should supporter role changes appear in the audit log as their own rows?**
Background: today they leave no Modbot row, only VRChat's/Discord's own, which cannot say why (that is the gap #4 points at). Giving them a row adds a few lines to the log whenever a supporter joins or lapses (new fact types, moderation retention, kept forever like every other role change).
- A: yes, new rows
- B: no new rows; stamp VRChat/Discord's entry only from the supporter table (more code, less reliable, nothing for a change that failed)
Recommendation: A.

**Q3. Order against #4?**
Background: #4 asks why one specific role was taken. A read-only look at the live audit log and the grant table may answer it in an hour, and then the chip is a confirmation. Doing it first costs nothing on this plan.
- A: build this plan now; #4 is answered by the chip afterwards
- B: do the read-only #4 look first, then build
Recommendation: B only if you need the answer this week, otherwise A.

## Owner's answers (2026-12-05)

Settled by the driver on the recommended options, reported to the owner:

1. All ten automatic features carry a cause, not only the six the issue names.
2. Supporter role changes get their own audit rows.
3. Build now; the read-only look at the live log for #4 does not wait for this.
