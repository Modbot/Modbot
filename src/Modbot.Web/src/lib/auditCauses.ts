import type { AuditCause, AuditCauseOption, AuditEntry } from './api.ts'
import { chipFor, type FilterChip, type FilterOption } from './filters.ts'
import type { FactRow } from './factRows.ts'

/**
 * What caused an entry, as the audit log shows it: a small chip on the row, and the two filters
 * ("Caused by" and "Rule") the chip sets. Pure, so a test can check them without a browser.
 */

/**
 * The automatic features' keys, which the server never renames. "Is not" on Caused by is the rest of
 * this list, which the server takes as a plain list, the way "is not" on Source is.
 */
export const CAUSE_FEATURES = [
  'automod',
  'automatic-roles',
  'role-sync',
  'staff-roles',
  'list-roles',
  'supporters',
  'join-gate',
  'linked-roles',
  'role-menus',
  'ban-copy',
]

/** The causes of a row: the shown entry's, else those of the other sources' copies of it. Each cause once. */
export function rowCauses({ entry, also }: FactRow): AuditCause[] {
  const seen = new Set<string>()
  const found: AuditCause[] = []

  for (const cause of [entry, ...also].flatMap((fact: AuditEntry) => fact.causedBy ?? [])) {
    const key = `${cause.feature}\n${cause.ruleId}`
    if (seen.has(key)) continue
    seen.add(key)
    found.push(cause)
  }

  return found
}

/** A cause as the chip reads it: the feature, then the rule, and "(deleted)" after a rule that is gone. */
export function causeWords(cause: AuditCause): string {
  if (!cause.ruleName) return cause.featureLabel
  return `${cause.featureLabel} · ${cause.ruleName}${cause.ruleDeleted ? ' (deleted)' : ''}`
}

/** The chips with the Caused by and Rule filters set to this cause alone; the other filters stay. */
export function withCause(chips: FilterChip[], cause: AuditCause): FilterChip[] {
  return [
    ...chips.filter((c) => c.property !== 'causedBy' && c.property !== 'rule'),
    { property: 'causedBy', operator: 'is', values: [cause.feature] },
    ...(cause.ruleId ? [{ property: 'rule', operator: 'is', values: [cause.ruleId] } satisfies FilterChip] : []),
  ]
}

/**
 * The Rule filter's choices: the rules of the features the Caused by chip names, each under its
 * feature. A rule the chip holds that the list no longer has -- a deleted one, reached from a row's
 * chip -- is named from the rows on screen, so the chip can say what it is.
 */
export function ruleOptions(causes: AuditCauseOption[], entries: AuditEntry[], chips: FilterChip[]): FilterOption[] {
  const picked = chipFor(chips, 'causedBy')
  const features = picked?.operator === 'is' ? picked.values : []

  const options: FilterOption[] = causes
    .filter((c) => features.includes(c.feature))
    .flatMap((c) => c.rules.map((r) => ({ value: r.id, label: r.name, group: c.label })))

  const onScreen = entries.flatMap((entry) => entry.causedBy ?? [])
  for (const id of chipFor(chips, 'rule')?.values ?? []) {
    if (options.some((o) => o.value === id)) continue
    const seen = onScreen.find((c) => c.ruleId === id)
    options.push({
      value: id,
      label: seen ? `${seen.ruleName || id}${seen.ruleDeleted ? ' (deleted)' : ''}` : id,
      group: seen?.featureLabel,
    })
  }

  return options
}
