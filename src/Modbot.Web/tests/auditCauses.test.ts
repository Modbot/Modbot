import assert from 'node:assert/strict'
import { test } from 'node:test'
import type { AuditCause, AuditCauseOption, AuditEntry } from '../src/lib/api.ts'
import { CAUSE_FEATURES, causeWords, rowCauses, ruleOptions, withCause } from '../src/lib/auditCauses.ts'
import { decodeChip, encodeChip, type FilterChip } from '../src/lib/filters.ts'
import { auditQueryFrom } from '../src/lib/pageFilters.ts'

const roles: AuditCause = {
  feature: 'automatic-roles',
  featureLabel: 'Automatic roles',
  ruleId: 'rule-1',
  ruleName: 'Moderators need clips',
  ruleDeleted: false,
}

const gone: AuditCause = { ...roles, ruleId: 'rule-2', ruleName: 'Old rule', ruleDeleted: true }

const linked: AuditCause = {
  feature: 'linked-roles',
  featureLabel: 'Linked accounts',
  ruleId: '',
  ruleName: '',
  ruleDeleted: false,
}

const entry = (id: number, causedBy?: AuditCause[] | null) => ({ id, causedBy }) as AuditEntry

test('the chip names the feature and the rule, and says when the rule is gone', () => {
  assert.equal(causeWords(roles), 'Automatic roles · Moderators need clips')
  assert.equal(causeWords(gone), 'Automatic roles · Old rule (deleted)')
  assert.equal(causeWords(linked), 'Linked accounts')
})

test('a row with no cause has none, and the other sources copy of it fills in when the shown one has none', () => {
  assert.deepEqual(rowCauses({ entry: entry(1), also: [] }), [])
  assert.deepEqual(rowCauses({ entry: entry(1, []), also: [entry(2, null)] }), [])
  assert.deepEqual(rowCauses({ entry: entry(1), also: [entry(2, [roles])] }), [roles])
})

test('a cause both copies of a row carry is shown once', () => {
  assert.deepEqual(rowCauses({ entry: entry(1, [roles, gone]), also: [entry(2, [roles])] }), [roles, gone])
})

test('clicking a cause sets its feature and rule and keeps the other filters', () => {
  const other: FilterChip = { property: 'actor', operator: 'is', values: ['usr_mod'] }
  const before: FilterChip[] = [
    other,
    { property: 'causedBy', operator: 'is', values: ['automod'] },
    { property: 'rule', operator: 'is', values: ['x'] },
  ]

  assert.deepEqual(withCause(before, roles), [
    other,
    { property: 'causedBy', operator: 'is', values: ['automatic-roles'] },
    { property: 'rule', operator: 'is', values: ['rule-1'] },
  ])
})

test('a cause with no rule sets only the feature', () => {
  assert.deepEqual(withCause([], linked), [{ property: 'causedBy', operator: 'is', values: ['linked-roles'] }])
})

test('the two chips ask the server for the feature keys and the rule ids, and survive the address', () => {
  const chips = withCause([], roles).map((c) => decodeChip(encodeChip(c))!)
  const query = auditQueryFrom(chips)

  assert.deepEqual(query.causedBy, ['automatic-roles'])
  assert.deepEqual(query.rule, ['rule-1'])
  assert.equal(auditQueryFrom([]).causedBy, undefined)
  assert.equal(auditQueryFrom([]).rule, undefined)
})

test('a rule id with a comma or a colon in it comes back from the address whole', () => {
  const chip: FilterChip = { property: 'rule', operator: 'is', values: ['a,b:c'] }
  assert.deepEqual(decodeChip(encodeChip(chip)), chip)
})

test('is not on Caused by asks for the other features', () => {
  const query = auditQueryFrom([{ property: 'causedBy', operator: 'is-not', values: ['automod', 'ban-copy'] }])

  assert.deepEqual(query.causedBy, CAUSE_FEATURES.filter((f) => f !== 'automod' && f !== 'ban-copy'))
})

test('the Rule choices are the rules of the picked features, each under its feature', () => {
  const causes: AuditCauseOption[] = [
    { feature: 'automod', label: 'AutoMod', rules: [{ id: 'm1', name: 'No links' }] },
    { feature: 'automatic-roles', label: 'Automatic roles', rules: [{ id: 'rule-1', name: 'Moderators need clips' }] },
  ]

  assert.deepEqual(ruleOptions(causes, [], [{ property: 'causedBy', operator: 'is', values: ['automatic-roles'] }]), [
    { value: 'rule-1', label: 'Moderators need clips', group: 'Automatic roles' },
  ])
  assert.deepEqual(ruleOptions(causes, [], []), [])
})

test('a rule that is gone from the list is named from the rows on screen', () => {
  const chips: FilterChip[] = withCause([], gone)
  const [option] = ruleOptions([], [entry(1, [gone])], chips)

  assert.deepEqual(option, { value: 'rule-2', label: 'Old rule (deleted)', group: 'Automatic roles' })
  assert.equal(ruleOptions([], [], chips)[0].label, 'rule-2')
})
