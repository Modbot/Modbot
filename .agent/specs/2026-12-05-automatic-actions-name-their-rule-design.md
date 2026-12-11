# Automatic actions name their rule — design

Built for GitHub issue #8 (related #4). The plan with the steps and the owner's answers is
`.agent/plans/2026-12-05-automatic-actions-name-their-rule.md`; this file keeps the reasoning.

## What it does

When Modbot acts on its own, the audit entry carries a **cause**: a feature and, where the feature
has one, the rule's name. VRChat's and Discord's own entries for the same change carry it too, when
Modbot can prove the link. The entry shows a chip; the audit log filters on **Caused by** and
**Rule**.

## Decisions

- **Plain words.** The name is *cause*: table `modbot_fact_cause`, entity `FactCause`, API field
  `causedBy`, filters `causedBy` and `rule`, UI labels "Caused by" and "Rule".
- **A derived table, not a payload key and not new columns on `modbot_event`.** Facts are never
  updated. VRChat's own entries arrive after the Modbot fact and must be stamped without touching
  them. A table is rebuilt for old history without rewriting 100k+ rows of a partitioned table, and
  the filter is a plain index. This is the same reasoning as `modbot_linked_fact`. Payloads keep
  their `ruleId` and `ruleName` as they were.
- **Row shape.** One row per fact, feature and rule: `fact_id`, `occurred_at` (the fact's, because
  the table is partitioned by it), `feature`, `rule_id` (text, empty when the feature has no rule;
  text because a gate step or a setting has no Guid), `rule_name` (text saved at the time),
  `found_at` (from `IModbotClock`). An AutoMod action asked for by two rules has two rows.
- **Feature keys** are stable, lower-case and never renamed; labels may change: `automod`,
  `automatic-roles`, `role-sync`, `staff-roles`, `list-roles`, `supporters`, `join-gate`,
  `linked-roles`, `role-menus`, `ban-copy`.
- **A writer says it** with an optional `CausedBy` on `FactRecord`. The rows are written in the same
  call as the fact, inside a try/catch that loses only the cause rows on failure.
- **Renamed or deleted rules.** An entry shows the rule's current name while the rule exists, else
  the saved name followed by "(deleted)". The filter works on the rule id, so a rename never breaks
  a saved filter and a deleted rule stays filterable.
- **Old entries.** A rebuild, run once per deployment and keyed on a version number, fills cause rows
  from what old Modbot facts already carry in their payloads, then runs the matcher. What cannot be
  proved stays blank: it is never guessed from the actor alone.
- **Matching VRChat's and Discord's entries to the Modbot fact behind them.** Same platform, person,
  role and direction, within **10 minutes** either side, one-to-one, nearest in time first. The
  window is wide because the role writers stamp their facts with the time the pass started, not the
  time of the call. Nearest-first one-to-one keeps give-then-take of one role on one person (the #4
  case) from mixing up. VRChat entries match only when the actor is Modbot's own session account.
  `SyncDiff` entries never match, because they have a time window and no "who". A ban or kick main
  entry copies the cause rows of the AutoMod follower it is already linked to. Matching runs in both
  arrival orders, with a safety net in the review job.
- **Supporters get audit rows.** New fact types `modbot.supporter.role.give` and `.take`, with the
  tier as the rule. Nothing is written for a call that failed or an owner who was skipped.
- **Permission.** Cause rows are readable with the entry and follow the entry's type visibility. No
  new permission.
- **Retention.** Cause rows go with their partition and with a person purge.

## Not covered

- Facts sent out through the API events stream or webhooks do not carry `causedBy`.
- A role change made by hand has an actor and no cause.
- An old VRChat role entry with no Modbot fact behind it (every supporter change before this) has no
  chip.
