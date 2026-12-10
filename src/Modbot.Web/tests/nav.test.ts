import assert from 'node:assert/strict'
import { test } from 'node:test'
import {
  CREDITS_PATH,
  GO_TO_KEYS,
  IAM_PATH,
  MOVED,
  NAV,
  goesByName,
  listedPages,
  matchRank,
  MEMBERS_PATH,
  mayOpen,
  membersAddress,
  menuPages,
  offered,
  otherWords,
  shownAs,
  sidebarEntry,
  sidebarRows,
  titleWithCount,
  waitingTotal,
} from '../src/lib/nav.ts'
import type { CurrentUser } from '../src/lib/api.ts'

test('the waiting total adds up the counts the sidebar shows', () => {
  assert.equal(waitingTotal({}), 0)
  assert.equal(waitingTotal({ reviews: 2 }), 2)
  assert.equal(waitingTotal({ reviews: 2, flags: 5 }), 7)
})

test('a count that is not a real positive number adds nothing', () => {
  assert.equal(waitingTotal({ reviews: 0, flags: 3 }), 3)
  assert.equal(waitingTotal({ reviews: -4, flags: 3 }), 3)
  assert.equal(waitingTotal({ reviews: Number.NaN, flags: Number.POSITIVE_INFINITY }), 0)
})

test('the tab title carries the total only while something is waiting', () => {
  assert.equal(titleWithCount('Modbot', 3), '(3) Modbot')
  assert.equal(titleWithCount('Modbot', 0), 'Modbot')
  assert.equal(titleWithCount('Modbot', 50, true), '(50+) Modbot')
  assert.equal(titleWithCount('Modbot', 0, true), 'Modbot')
})

function person(...permissionNames: string[]): CurrentUser {
  return { permissionNames } as CurrentUser
}

test('credits is open to somebody with no permissions at all', () => {
  assert.equal(mayOpen(person(), 'credits'), true)
})

test('living under /settings does not put credits behind the settings permission', () => {
  assert.ok(CREDITS_PATH.startsWith('/settings'))
  assert.equal(mayOpen(person(), 'settings'), false)
  assert.equal(mayOpen(person(), 'credits'), true)
})

test('the old credits address still leads to the page', () => {
  assert.equal(MOVED['/credits'], CREDITS_PATH)
})

test('Health is off the page list and its permission is unchanged', () => {
  const health = NAV.find((n) => n.id === 'health')

  assert.ok(health && 'hidden' in health && health.hidden)
  assert.equal(mayOpen(person(), 'health'), false)
  assert.equal(mayOpen(person('ViewOperationalLog'), 'health'), true)
})

test('Settings sits under System, the heading Setup was renamed to', () => {
  const settings = NAV.find((n) => n.id === 'settings')

  assert.ok(settings && 'group' in settings && settings.group === 'System')
  assert.ok(!NAV.some((n) => 'group' in n && n.group === 'Setup'))
})

test('Users and Roles are no longer pages of their own', () => {
  assert.ok(!NAV.some((n) => n.id === 'users'))
  assert.ok(!NAV.some((n) => n.id === 'roles'))
})

test('the old Users and Roles addresses lead to the half of the IAM tab they named', () => {
  assert.equal(MOVED['/users'], `${IAM_PATH}/users`)
  assert.equal(MOVED['/roles'], `${IAM_PATH}/roles`)
  assert.ok(IAM_PATH.startsWith('/settings'))
})

test('Settings opens for somebody who may manage only users or only roles', () => {
  assert.equal(mayOpen(person('ManageUsers'), 'settings'), true)
  assert.equal(mayOpen(person('ManageRoles'), 'settings'), true)
  assert.equal(mayOpen(person('ManageSettings'), 'settings'), true)
  assert.equal(mayOpen(person('ViewMembers'), 'settings'), false)
})

test('Settings opens for somebody who may pair a companion, for their Paired companions', () => {
  assert.equal(mayOpen(person('PairCompanion'), 'settings'), true)
})

test('People opens with See profiles, and with See members for the Members view', () => {
  assert.equal(mayOpen(person('ViewProfile'), 'people'), true)
  assert.equal(mayOpen(person('ViewMembers'), 'people'), true)
  assert.equal(mayOpen(person('ViewMembers'), 'members'), true)
  assert.equal(mayOpen(person('ViewProfile'), 'members'), false)
  assert.equal(mayOpen(person('ViewAnalytics'), 'people'), false)
})

test('Members is off the page list, a view of People, which the sidebar lights', () => {
  const members = NAV.find((n) => n.id === 'members')

  assert.ok(members && 'hidden' in members && members.hidden)
  assert.equal(sidebarEntry('members'), 'people')
  assert.equal(MEMBERS_PATH, '/people?f=membership%3Ais%3Amember')
})

test('Members is still offered by name and keeps its chord', () => {
  const members = NAV.find((n) => n.id === 'members')

  assert.ok(members && goesByName(members))
  assert.equal(GO_TO_KEYS.members, 'm')
})

test('Requests asks for its own permission, not See members', () => {
  assert.equal(mayOpen(person('ViewJoinRequests'), 'requests'), true)
  assert.equal(mayOpen(person('ViewMembers'), 'requests'), false)
})

test('every page with a go-to chord has its own letter', () => {
  const letters = Object.values(GO_TO_KEYS).filter((l) => l !== '')

  assert.ok(letters.every((l) => /^[a-z]$/.test(l)))
  assert.equal(new Set(letters).size, letters.length)
})

test('no heading in the sidebar shares a name with a page in it, except the page the heading is', () => {
  const labels = new Set<string>(NAV.filter((n) => !('heads' in n)).map((n) => n.label))
  const groups = NAV.flatMap((n) => ('group' in n ? [n.group as string] : []))

  assert.ok(!groups.some((g) => labels.has(g)), 'a heading repeats a page name')
})

test('Reviews sits beside Flags, under the same heading', () => {
  const at = (id: string) => NAV.findIndex((n) => n.id === id)
  const reviews = NAV[at('reviews')]
  const flags = NAV[at('flags')]

  assert.equal(at('reviews'), at('flags') + 1)
  assert.ok('group' in reviews && 'group' in flags && reviews.group === flags.group)
})

test('Appeals follows Bans, opens with See profiles, and has no g letter', () => {
  const shown = NAV.filter((n) => !('hidden' in n && n.hidden)).map((n) => n.id)

  assert.equal(shown.indexOf('appeals'), shown.indexOf('bans') + 1)
  assert.equal(mayOpen(person('ViewProfile'), 'appeals'), true)
  assert.equal(mayOpen(person('Unban'), 'appeals'), false)
  assert.equal(GO_TO_KEYS.appeals, '')
})

test('Reports follows Reviews, opens with See reports, and has no g letter', () => {
  const shown = NAV.filter((n) => !('hidden' in n && n.hidden)).map((n) => n.id)

  assert.equal(shown.indexOf('reports'), shown.indexOf('reviews') + 1)
  assert.equal(mayOpen(person('ViewReports'), 'reports'), true)
  assert.equal(mayOpen(person('HandleReports'), 'reports'), false)
  assert.equal(mayOpen(person('ReviewTickets'), 'reports'), false)
  assert.equal(mayOpen(person('Administrator'), 'reports'), true)
  assert.equal(GO_TO_KEYS.reports, '')
})

test('Community heads the pages from Requests to Availability, each of which names it', () => {
  const shown = NAV.filter((n) => !('hidden' in n && n.hidden))
  const community = shown.filter((n) => 'group' in n && n.group === 'Community')
  const first = shown.indexOf(community[0])

  assert.deepEqual(
    community.map((n) => n.id),
    ['requests', 'people', 'live', 'bans', 'appeals', 'flags', 'reviews', 'reports', 'audit', 'calendar', 'event-categories', 'world-lists', 'marketing', 'giveaways', 'votes', 'supporters', 'points', 'lists', 'terms-and-rules', 'partners', 'availability'],
  )
  assert.deepEqual(shown.slice(first, first + community.length), community)
})

test('Marketing sits after World lists and before Giveaways, opens with See posts, and goes by g q', () => {
  const shown = NAV.filter((n) => !('hidden' in n && n.hidden)).map((n) => n.id)

  assert.equal(shown.indexOf('marketing'), shown.indexOf('world-lists') + 1)
  assert.equal(shown.indexOf('giveaways'), shown.indexOf('marketing') + 1)
  assert.equal(mayOpen(person('ViewPosts'), 'marketing'), true)
  assert.equal(mayOpen(person('ViewCalendar', 'ManageGroupPosts'), 'marketing'), false)
  assert.equal(GO_TO_KEYS.marketing, 'q')
  assert.equal(Object.values(GO_TO_KEYS).filter((k) => k === 'q').length, 1)
})

test("Marketing's lists light Marketing, and its bare address opens the first list", () => {
  for (const id of ['marketing-sent', 'marketing-drafts', 'marketing-failed'] as const) {
    assert.equal(sidebarEntry(id), 'marketing')
    assert.equal(mayOpen(person('ViewPosts'), id), true)
  }
  assert.equal(MOVED['/marketing'], '/marketing/scheduled')
})

test('the palette finds Marketing by the words a moderator types', () => {
  const marketing = NAV.find((n) => n.id === 'marketing')
  assert.ok(marketing)
  assert.notEqual(matchRank('announcements', marketing.label, otherWords(marketing)), null)
  assert.notEqual(matchRank('schedule post', marketing.label, otherWords(marketing)), null)
})

test('Integrations follows Community and holds VRChat, Discord and Bluesky, whose tabs still light them', () => {
  const shown = NAV.filter((n) => !('hidden' in n && n.hidden))
  const integrations = shown.filter((n) => 'group' in n && n.group === 'Integrations')
  const lastCommunity = shown.map((n) => ('group' in n ? n.group : undefined)).lastIndexOf('Community')

  assert.deepEqual(integrations.map((n) => n.id), ['analytics-group', 'analytics-server', 'bluesky'])
  assert.equal(shown.indexOf(integrations[0]), lastCommunity + 1)
  assert.equal(sidebarEntry('analytics-instances'), 'analytics-group')
  assert.equal(sidebarEntry('discord-members'), 'analytics-server')
})

test("a page opened from the VRChat or Discord page's tab row carries that page's name", () => {
  assert.equal(shownAs('people', 'members', null), 'analytics-group')
  assert.equal(shownAs('bans', 'bans', null), 'analytics-group')
  assert.equal(shownAs('audit', 'group-settings', null), 'analytics-group')
  assert.equal(shownAs('bans', null, 'bans'), 'analytics-server')
  assert.equal(sidebarEntry(shownAs('people', 'members', null)), 'analytics-group')
})

test('a page opened from anywhere else carries its own name', () => {
  assert.equal(shownAs('people', null, null), 'people')
  assert.equal(shownAs('bans', null, null), 'bans')
  assert.equal(sidebarEntry(shownAs('members', null, null)), 'people')
})

test('the Community heading is still drawn without Requests', () => {
  const people = NAV.find((n) => n.id === 'people')

  assert.equal(mayOpen(person('ViewMembers'), 'requests'), false)
  assert.ok(people && 'group' in people && people.group === 'Community')
})

test('Now and Chat sit above every heading', () => {
  const shown = NAV.filter((n) => !('hidden' in n && n.hidden))

  assert.deepEqual(shown.slice(0, 2).map((n) => n.id), ['now', 'chat'])
  assert.ok(shown.slice(0, 2).every((n) => !('group' in n)))
})

test("Modbot's own log is not called just Logs, which the audit log and the popup also were", () => {
  assert.equal(NAV.find((n) => n.id === 'logs')?.label, "Modbot's log")
})

test('Discord members is off the page list, shown as part of Discord, which the sidebar lights', () => {
  const discordMembers = NAV.find((n) => n.id === 'discord-members')

  assert.ok(discordMembers && 'hidden' in discordMembers && discordMembers.hidden)
  assert.equal(sidebarEntry('discord-members'), 'analytics-server')
  assert.equal(sidebarEntry('analytics-server'), 'analytics-server')
  assert.equal(mayOpen(person('ViewMembers'), 'discord-members'), true)
})

test('the Discord Roles, Channels, Invites, Account links and Snapshots tabs are off the page list, light Discord, and need See analytics', () => {
  for (const id of ['discord-roles', 'discord-channels', 'discord-invites', 'discord-account-links', 'discord-snapshots'] as const) {
    const item = NAV.find((n) => n.id === id)

    assert.ok(item && 'hidden' in item && item.hidden, `${id} is in the page list`)
    assert.ok(item && goesByName(item), `${id} is not offered by name`)
    assert.equal(sidebarEntry(id), 'analytics-server')
    assert.equal(mayOpen(person('ViewAnalytics'), id), true)
    assert.equal(mayOpen(person('ViewMembers'), id), false)
    assert.equal(mayOpen(person('ManageSettings'), id), false)
  }
})

test('Discord members is still offered by name and keeps its chord', () => {
  const discordMembers = NAV.find((n) => n.id === 'discord-members')

  assert.ok(discordMembers && goesByName(discordMembers))
  assert.equal(GO_TO_KEYS['discord-members'], 'd')
})

test('a page off the list with no page over it is not offered by name', () => {
  for (const id of ['cases', 'credits', 'health', 'account']) {
    const item = NAV.find((n) => n.id === id)
    assert.ok(item && !goesByName(item), `${id} is offered by name`)
  }
})

test('every page shown as part of another points at one in the sidebar', () => {
  for (const item of NAV) {
    if (!('under' in item)) continue
    const over = NAV.find((n) => n.id === item.under)
    assert.ok(over && !('hidden' in over && over.hidden), `${item.id} is under a page not in the sidebar`)
  }
})

test('every page in the sidebar has a go-to chord, but Reports, Appeals, Votes, Supporters, Points, Event categories, Partners, Terms and rules, Bluesky and Feedback: all twenty-six letters are taken', () => {
  for (const item of NAV) {
    if ('hidden' in item && item.hidden) continue
    if (item.id === 'feedback' || item.id === 'reports' || item.id === 'event-categories' || item.id === 'partners' || item.id === 'appeals' || item.id === 'votes' || item.id === 'supporters' || item.id === 'points' || item.id === 'terms-and-rules' || item.id === 'bluesky') continue
    assert.notEqual(GO_TO_KEYS[item.id], '', `${item.id} has no letter`)
  }
})

test('Now is the first page and needs no permission of its own', () => {
  assert.equal(NAV[0].id, 'now')
  assert.equal(mayOpen(person(), 'now'), true)
  assert.equal(GO_TO_KEYS.now, 'k')
})

test('/members goes to the Members view of People, keeping the rest of the address', () => {
  assert.equal(membersAddress('/members', ''), MEMBERS_PATH)
  assert.equal(membersAddress('/members', '?page=3&subject=usr_1'), '/people?page=3&subject=usr_1&f=membership%3Ais%3Amember')
})

test("the member list's Status chip becomes People's Membership chip, and its other chips carry over", () => {
  assert.equal(membersAddress('/members', '?f=status:is:current'), MEMBERS_PATH)
  assert.equal(membersAddress('/members', '?f=status:is:left&f=role:is:grol_a'), '/people?f=membership%3Ais%3Aleft&f=role%3Ais%3Agrol_a')

  // Its "everybody" is no Membership chip at all, and "no filters" stays "no filters".
  assert.equal(membersAddress('/members', '?f=status:is:all&f=hasRole:yes:'), '/people?f=hasRole%3Ayes%3A')
  assert.equal(membersAddress('/members', '?f='), '/people?f=')
})

test('an old member list address on / goes to People too, and so does an old alert', () => {
  assert.equal(membersAddress('/', '?f=status:is:current'), MEMBERS_PATH)
  assert.equal(membersAddress('/', '?page=3&subject=usr_1'), '/people?page=3&subject=usr_1&f=membership%3Ais%3Amember')
  assert.equal(
    membersAddress('/', '?joinedFrom=2026-03-10T12%3A00%3A00Z&joinedTo=2026-03-10T13%3A00%3A00Z'),
    '/people?joinedFrom=2026-03-10T12%3A00%3A00Z&joinedTo=2026-03-10T13%3A00%3A00Z&f=membership%3Ais%3Amember',
  )
})

test('a plain /, a person link on /, and every other address stay where they are', () => {
  assert.equal(membersAddress('/', ''), null)
  assert.equal(membersAddress('/', '?subject=usr_1'), null)
  assert.equal(membersAddress('/people', '?f=membership:is:member'), null)
  assert.equal(membersAddress('/audit', '?f=type:is:x'), null)
})

test("Instances is off the page list, shown as the VRChat page's Instances tab, which lights VRChat", () => {
  const instances = NAV.find((n) => n.id === 'analytics-instances')

  assert.ok(instances && 'hidden' in instances && instances.hidden)
  assert.equal(sidebarEntry('analytics-instances'), 'analytics-group')
  assert.equal(mayOpen(person('ViewAnalytics'), 'analytics-instances'), true)
})

test('Instances is still offered by name and keeps its chord', () => {
  const instances = NAV.find((n) => n.id === 'analytics-instances')

  assert.ok(instances && goesByName(instances))
  assert.equal(GO_TO_KEYS['analytics-instances'], 'i')
})

test('Stats sits beside Now and Chat with no heading, and the Analytics heading is gone', () => {
  const shown = NAV.filter((n) => !('hidden' in n && n.hidden))
  const stats = NAV.find((n) => n.id === 'stats')

  assert.deepEqual(shown.slice(0, 3).map((n) => n.id), ['now', 'chat', 'stats'])
  assert.ok(stats && !('group' in stats))
  assert.ok(!NAV.some((n) => 'group' in n && (n.group as string) === 'Analytics'))
  assert.ok(!NAV.some((n) => (n.id as string) === 'analytics-team' || (n.id as string) === 'analytics-worlds'))
})

test('the Stats tabs light Stats and need what Stats needs', () => {
  for (const id of ['stats-activity', 'stats-moderation', 'stats-regulars'] as const) {
    assert.equal(sidebarEntry(id), 'stats')
    assert.equal(mayOpen(person('ViewAnalytics'), id), true)
    assert.equal(mayOpen(person('ViewMembers'), id), false)
  }
})

test('Team and Worlds open the Stats tabs they became, and Stats opens on Growth', () => {
  assert.equal(MOVED['/analytics/team'], '/stats/moderation')
  assert.equal(MOVED['/analytics/worlds'], '/stats/activity')
  assert.equal(MOVED['/stats'], '/stats/growth')
})

test('the palette still finds the team and the worlds', () => {
  const find = (typed: string) => NAV.filter((n) => matchRank(typed, n.label, otherWords(n)) !== null).map((n) => n.id)

  assert.ok(find('team').includes('stats-moderation'))
  assert.ok(find('worlds').includes('stats-activity'))
  assert.ok(find('came back').includes('stats-regulars'))
})

test("the VRChat page's Posts and Settings tabs light VRChat and ask for their own permissions", () => {
  assert.equal(sidebarEntry('group-posts'), 'analytics-group')
  assert.equal(sidebarEntry('group-settings'), 'analytics-group')

  assert.equal(mayOpen(person('ViewAnalytics'), 'group-posts'), true)
  assert.equal(mayOpen(person('ViewMembers'), 'group-posts'), false)

  assert.equal(mayOpen(person('ViewAnalytics'), 'group-settings'), false)
  assert.equal(mayOpen(person('EditGroupProfile'), 'group-settings'), true)
})

test("the VRChat page's Roles, Gallery and Invites tabs light VRChat and ask for their own permissions", () => {
  for (const id of ['group-roles', 'group-gallery', 'group-invites'] as const) assert.equal(sidebarEntry(id), 'analytics-group')

  assert.equal(mayOpen(person('EditGroupProfile'), 'group-roles'), false)
  assert.equal(mayOpen(person('ManageGroupRoles'), 'group-roles'), true)

  assert.equal(mayOpen(person('ViewAnalytics'), 'group-gallery'), true)
  assert.equal(mayOpen(person('ViewMembers'), 'group-gallery'), false)

  assert.equal(mayOpen(person('ViewAnalytics'), 'group-invites'), false)
  assert.equal(mayOpen(person('ManageGroupInvites'), 'group-invites'), true)
})

/** The pages the palette offers for what was typed, best match first, as the palette orders them. */
function palette(typed: string): string[] {
  return NAV.filter(goesByName)
    .map((n) => ({ label: n.label, rank: matchRank(typed, n.label, [...otherWords(n), 'Go to']) }))
    .filter((r) => r.rank !== null)
    .sort((a, b) => (a.rank ?? 0) - (b.rank ?? 0))
    .map((r) => r.label)
}

test('the words a moderator types find the page they mean', () => {
  assert.equal(palette('join')[0], 'Requests')
  assert.equal(palette('events')[0], 'Calendar')
  assert.equal(palette('banned')[0], 'Bans')
  assert.equal(palette('kick')[0], 'Audit log')
  assert.equal(palette('voice')[0], 'Live')
})

test("the group's Members comes before Discord members", () => {
  assert.deepEqual(palette('members'), ['Members', 'Discord members'])
})

test('a page named by what was typed comes before one that only answers to it', () => {
  assert.deepEqual(palette('instances').slice(0, 2), ['Instances', 'Live'])
})

test('a match on the label ranks exact, then start, then anywhere, then other words', () => {
  assert.equal(matchRank('audit log', 'Audit log'), 0)
  assert.equal(matchRank('aud', 'Audit log'), 1)
  assert.equal(matchRank('log', 'Audit log'), 2)
  assert.equal(matchRank('history', 'Audit log', ['kick', 'history']), 3)
  assert.equal(matchRank('ban list', 'Bans', ['ban list']), 3)
  assert.equal(matchRank('voice', 'Bans', ['banned']), null)
})

test('case and extra spaces do not matter, and nothing typed matches everything', () => {
  assert.equal(matchRank('  MEMBERS ', 'Members'), 0)
  assert.equal(matchRank('', 'Bans'), 0)
})

test('the page list holds what the sidebar and the phone grid show, in NAV order', () => {
  const ids = listedPages(person('ViewAnalytics', 'ViewProfile', 'ViewAuditLog')).map((item) => item.id)
  assert.deepEqual(ids, ['now', 'stats', 'people', 'bans', 'appeals', 'flags', 'audit', 'points', 'terms-and-rules', 'analytics-group', 'analytics-server', 'bluesky'])
})

test('the page list leaves out pages that are part of another and pages this person may not open', () => {
  const ids = listedPages(person('ViewAnalytics', 'ViewOperationalLog')).map((item) => item.id)
  assert.ok(!ids.includes('stats-activity'))
  assert.ok(!ids.includes('health'))
  assert.ok(!ids.includes('account'))
  assert.ok(!ids.includes('bans'))
  assert.ok(ids.includes('logs'))
})

test('Chat is offered only while AI chat is on, to somebody who may use it', () => {
  const chat = NAV.find((n) => n.id === 'chat')
  assert.ok(chat)

  const on = { permissionNames: ['UseAiChat'], chatOn: true } as CurrentUser
  const off = { permissionNames: ['UseAiChat'], chatOn: false } as CurrentUser
  const notAllowed = { permissionNames: ['ViewMembers'], chatOn: true } as CurrentUser

  assert.equal(offered(on, chat), true)
  assert.equal(offered(off, chat), false)
  assert.equal(offered(notAllowed, chat), false)

  assert.ok(listedPages(on).some((n) => n.id === 'chat'))
  assert.ok(!listedPages(off).some((n) => n.id === 'chat'))
  assert.ok(!listedPages(notAllowed).some((n) => n.id === 'chat'))
})

test('a direct link to Chat still opens the page while AI chat is off', () => {
  const off = { permissionNames: ['UseAiChat'], chatOn: false } as CurrentUser

  assert.equal(mayOpen(off, 'chat'), true)
  assert.equal(mayOpen(person('ViewMembers'), 'chat'), false)
})

test('pages with no switch are offered to whoever may open them', () => {
  const now = NAV.find((n) => n.id === 'now')
  const bans = NAV.find((n) => n.id === 'bans')
  assert.ok(now && bans)

  assert.equal(offered(person(), now), true)
  assert.equal(offered(person('ViewAuditLog'), bans), true)
  assert.equal(offered(person(), bans), false)
})

test('the Integrations heading opens the Integrations page, for somebody who may change settings', () => {
  const rows = sidebarRows(person('ViewAnalytics', 'ManageSettings'))
  const heading = rows.findIndex((r) => r.kind === 'heading' && r.label === 'Integrations')

  assert.deepEqual(rows[heading], { kind: 'heading', label: 'Integrations', page: 'integrations' })
  assert.deepEqual(
    rows.slice(heading + 1, heading + 4).map((r) => (r.kind === 'page' ? r.item.id : r.label)),
    ['analytics-group', 'analytics-server', 'bluesky'],
  )
  assert.ok(!rows.some((r) => r.kind === 'page' && r.item.id === 'integrations'))
})

test('without Change settings the Integrations heading is only a name over VRChat, Discord and Bluesky', () => {
  const rows = sidebarRows(person('ViewAnalytics'))

  assert.ok(rows.some((r) => r.kind === 'heading' && r.label === 'Integrations' && r.page === null))
  assert.equal(mayOpen(person('ViewAnalytics'), 'integrations'), false)
  assert.ok(!menuPages(person('ViewAnalytics')).some((n) => n.id === 'integrations'))
})

test('the Integrations heading is drawn for somebody who may change settings but not see analytics', () => {
  const rows = sidebarRows(person('ManageSettings'))

  assert.ok(rows.some((r) => r.kind === 'heading' && r.label === 'Integrations' && r.page === 'integrations'))
  assert.ok(!rows.some((r) => r.kind === 'page' && r.item.id === 'analytics-group'))
})

test('a heading with no page of its own is drawn once, before the first page under it this person sees', () => {
  const rows = sidebarRows(person('ViewProfile'))
  const community = rows.filter((r) => r.kind === 'heading' && r.label === 'Community')

  assert.equal(community.length, 1)
  const at = rows.indexOf(community[0])
  assert.deepEqual(rows[at + 1], { kind: 'page', item: NAV.find((n) => n.id === 'people') })
  assert.ok(!rows.some((r) => r.kind === 'heading' && r.label === 'Integrations'))
})

test("the phone's Menu has an Integrations tile before VRChat and Discord", () => {
  const ids = menuPages(person('ViewAnalytics', 'ManageSettings')).map((n) => n.id)
  const at = ids.indexOf('integrations')

  assert.ok(at >= 0)
  assert.deepEqual(ids.slice(at, at + 4), ['integrations', 'analytics-group', 'analytics-server', 'bluesky'])
})

test('Bluesky is a page of its own for anybody who may read analytics, with no go-to letter', () => {
  assert.equal(mayOpen(person('ViewAnalytics'), 'bluesky'), true)
  assert.equal(mayOpen(person(), 'bluesky'), false)
  assert.equal(GO_TO_KEYS.bluesky, '')
  assert.equal(sidebarEntry('bluesky'), 'bluesky')
})

test('Integrations is offered by name in the palette, with no go-to letter', () => {
  const item = NAV.find((n) => n.id === 'integrations')

  assert.ok(item && goesByName(item))
  assert.equal(GO_TO_KEYS.integrations, '')
  assert.ok(!listedPages(person('ManageSettings')).some((n) => n.id === 'integrations'))
})

test('Availability opens with either of its two permissions, and with neither it is not offered', () => {
  assert.equal(mayOpen(person('EnterAvailability'), 'availability'), true)
  assert.equal(mayOpen(person('ViewAvailability'), 'availability'), true)
  assert.equal(mayOpen(person('EnterAvailability', 'ViewAvailability'), 'availability'), true)
  assert.equal(mayOpen(person('ViewCalendar', 'ViewMembers', 'ViewProfile'), 'availability'), false)
  assert.equal(mayOpen(person('Administrator'), 'availability'), true)

  const item = NAV.find((n) => n.id === 'availability')
  assert.ok(item)
  assert.equal(offered(person('ViewAvailability'), item), true)
  assert.equal(offered(person('ViewCalendar'), item), false)
  assert.ok(!listedPages(person('ViewCalendar')).some((n) => n.id === 'availability'))
})

test('Availability is the last page under Community, labelled Availability, and goes by g z', () => {
  const shown = NAV.filter((n) => !('hidden' in n && n.hidden))
  const community = shown.filter((n) => 'group' in n && n.group === 'Community')
  const item = NAV.find((n) => n.id === 'availability')

  assert.ok(item && 'group' in item && item.group === 'Community')
  assert.equal(item.label, 'Availability')
  assert.equal(community.at(-1)?.id, 'availability')
  assert.equal(GO_TO_KEYS.availability, 'z')
  assert.equal(Object.values(GO_TO_KEYS).filter((k) => k === 'z').length, 1)
})

test('Partners opens with Manage partners alone, and sits just before Availability', () => {
  const community = NAV.filter((n) => 'group' in n && n.group === 'Community').map((n) => n.id)

  assert.equal(community.indexOf('partners'), community.indexOf('availability') - 1)
  assert.equal(mayOpen(person('ManagePartners'), 'partners'), true)
  assert.equal(mayOpen(person('ViewCalendar', 'ManageSettings'), 'partners'), false)
})

test('Feedback opens with Review feedback alone, which Send feedback does not give, and heads System', () => {
  const system = NAV.filter((n) => 'group' in n && n.group === 'System').map((n) => n.id)

  assert.equal(system[0], 'feedback')
  assert.equal(mayOpen(person('ReviewFeedback'), 'feedback'), true)
  assert.equal(mayOpen(person('Administrator'), 'feedback'), true)
  assert.equal(mayOpen(person('SendFeedback'), 'feedback'), false)
  assert.equal(mayOpen(person('ManageSettings', 'ViewOperationalLog'), 'feedback'), false)
  assert.equal(mayOpen(person(), 'feedback'), false)
  assert.equal(GO_TO_KEYS.feedback, '')
})

test('the Feedback page shows in the sidebar and on the phone only for somebody who may review it', () => {
  const listed = (me: CurrentUser) => listedPages(me).map((item) => item.id)

  assert.ok(listed(person('ReviewFeedback')).includes('feedback'))
  assert.ok(!listed(person('SendFeedback', 'ViewOperationalLog')).includes('feedback'))
})

test('Terms and rules opens for anybody signed in, and sits between Lists and Partners', () => {
  const community = NAV.filter((n) => 'group' in n && n.group === 'Community').map((n) => n.id)

  assert.equal(community.indexOf('terms-and-rules'), community.indexOf('lists') + 1)
  assert.equal(community.indexOf('partners'), community.indexOf('terms-and-rules') + 1)
  assert.equal(community.indexOf('partners'), community.indexOf('availability') - 1)
  assert.equal(mayOpen(person(), 'terms-and-rules'), true)
  assert.equal(mayOpen(person('ManagePartners'), 'terms-and-rules'), true)
})

test('somebody who may only enter their times still gets the Community heading and the page', () => {
  const rows = sidebarRows(person('EnterAvailability'))

  assert.deepEqual(
    rows.map((r) => (r.kind === 'heading' ? r.label : r.item.id)),
    ['now', 'Community', 'terms-and-rules', 'availability'],
  )
})

test('the palette finds Availability by the words a moderator types', () => {
  const item = NAV.find((n) => n.id === 'availability')

  assert.ok(item)
  assert.notEqual(matchRank('availability', item.label, otherWords(item)), null)
  assert.notEqual(matchRank('free', item.label, otherWords(item)), null)
  assert.notEqual(matchRank('heatmap', item.label, otherWords(item)), null)
})
