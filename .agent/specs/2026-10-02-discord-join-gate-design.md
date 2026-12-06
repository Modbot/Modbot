# Modbot — The join gate (Discord)

- **Date:** 2026-10-02
- **Status:** Built with this document. The owner answered the four open choices on 2026-10-02
  (§12); everything else was the builder's call and is open to the owner.
- **Covers:** a gate for people joining the Discord server: what they see, what they must do to get
  in, the waiting time, the warning and the removal, the staff list, join spikes, running beside an
  older captcha bot, permissions, Discord's limits, what is stored, and what happens when Modbot is
  down
- **Depends on:** Discord account linking (2026-09-15), `/me` (2026-09-30), AI alerts ("People
  joining Discord" watcher), M5 §7 (bot permissions), API conventions §8 (Discord member actions)
- **Related:** the 2026-10-02 review of a real server, which listed a join gate among what Modbot
  does not do. No docs page named it as missing, so none changes for that

---

## 1. Why

A real server (the 2026-10-02 review of a 759-member community) runs three things to let people in:
a captcha bot that DMs every joiner, a second bot that @-mentions them in a public `do-this-now`
channel, and a kick after 30 minutes. About half of the joiners in a 38-hour window left again within
the hour. None of it knows the person's VRChat account, and 0 of the 759 are linked to one.

Modbot already has every piece but the gate itself: it sees joins (Server Members intent), DMs a
joiner with a button (`LinkPrompt`), proves a VRChat account (the bio code), knows VRChat's 18+ mark,
gives roles, and watches join counts (alerts). The gate joins them up.

## 2. What Discord already does, and why it is not enough

| Discord feature | What it does | Gap |
|---|---|---|
| Verification level ([docs][guild]) | Verified email, account older than 5 min, in the server 10 min, or a verified phone | Says nothing about who the person is |
| Rules Screening ([FAQ][rules]) | Joiner is `pending` (cannot talk, react or DM members) until they accept the rules. When they do, a member update arrives with `pending: false` ([docs][guild]) | One click, no link, no 18+ |
| Onboarding ([blog][onboard]) | Questions that hand out roles and channels | Cannot wait on anything outside Discord |
| Apply to Join ([support][apply]) | A form staff approve by hand before the person is in | Manual for every joiner |
| Raid Protection, Security Actions ([support][raid]) | Detects raids, asks suspicious joiners for a CAPTCHA for an hour, lets staff pause invites and DMs | Only during a detected raid |
| Linked Roles ([docs][linked]) | An app stores up to 5 values per user; a role can require them | The member must find and claim the role themselves; it gates a role, not entry |

So the gate is still Modbot's job, but it **stacks on top** of these. Discord's CAPTCHA and
verification level keep catching scripted accounts; Modbot's gate is about *who* the person is.
A button alone is not a captcha, and this design does not pretend it is.

The two support pages refused to be fetched while this was written; what is said about them comes
from Discord's own search snippets. The developer docs were read directly.

## 3. The shape: Modbot gives the member role

A **Join gate** card on Settings → Discord holds:

| Setting | Stored as | Notes |
|---|---|---|
| Join gate | `discord_gate_mode` | **Off**, **Watch only** or **On**. Off by default |
| Member role | `discord_gate_member_role_id` | The role that opens the server (on the reviewed server, "Villager"). Must be one the bot can assign |
| Gate channel | `discord_gate_channel_id` | The one channel `@everyone` can see |
| Message | `discord_gate_message` | The operator's own words (their rules), above the button in the gate channel |
| Link VRChat account | `discord_gate_needs_link` | A step, off by default |
| 18+ on VRChat | `discord_gate_needs_eighteen_plus` | A step, off by default; needs the link step |
| Remove after | `discord_gate_remove_after_minutes` | **Never**, 30 minutes, 1, 6, 12 or 24 hours, 2, 3 or 7 days. Never by default |
| Hold new joiners on a join spike | `discord_gate_hold_on_spike` | Automatic protection, off by default (§8) |
| Allow pausing invites | `discord_gate_pause_invites` | Off by default; needs Manage Server (§8) |

The operator sets channel permissions in Discord: `@everyone` sees the gate channel only, the member
role sees the rest. Modbot never rewrites channel permissions.

Modbot **gives the member role when the steps are done**. It does not put a "waiting" role on people
and take it off. So when Modbot is down, new joiners wait and nobody is let in unchecked (§10).

**Who is gated.** Only people who join while the gate is on, and who do not hold the member role.
Everyone already in the server is left alone. **Get in** works only for somebody with an open row,
which only a join (or the catch-up after downtime) makes. Anybody else who presses it -- here before
the gate, or whose member role a moderator took away -- is told to ask the staff, and no row or clock
starts (review round 2: Get in must not hand back a role taken away on purpose). Staff let them in by
giving the role in Discord. Staff joining (a Discord account a Modbot account holds), the server's
owner and bots are not gated at all. A join always starts a new row; a row still open from before is
closed as left.

**Changing the steps** re-bases the clocks as changing Remove after does (§6): everybody waiting goes
back to no later than halfway and is warned again.

**The pass** looks at the open rows a page of 200 at a time, carrying on where the last pass stopped
and starting over at the oldest after the end, so a crowd never keeps the newest from being seen. A
row skipped by a pass only loses time (at most two minutes count a pass).

**Locking.** Joins, presses, staff actions and the pass read the settings under the gate's lock.
A join and the catch-up only make rows; a second loop sends the waiting welcomes one at a time (§4)
without the lock, so a raid's direct messages never make a Hold or a settings save wait. The halfway
warning stays inside the pass, because whether it was delivered decides the row.

## 4. What a new member sees

1. They join. If Rules Screening is on, Discord shows its rules first. Modbot gives the member role
   only once Discord says `pending` is false.
2. **A DM** from the bot: "Welcome to **server**!" and a **Get in** button. A DM that fails for any
   reason (DMs closed, error 50007, or anything else): one mention of only that member in the gate
   channel, with the same button; neither is tried again. No other pings. The link prompt is not
   sent as well while the gate is on: one message, not two.
   Welcomes are paced, so many joins at once are not many DMs at once: at most one every 10 seconds
   (NOT MEASURED: Discord publishes no number for DMs), to whoever of those waiting joined first.
   The rows with no `welcomed_at` are the queue, so a restart loses nobody. When Discord says the
   bot is sending too fast (429, or error 40003), no welcome goes out for 10 minutes (NOT MEASURED)
   and that DM is not sent again (the mention still goes). Pressing one of the gate's buttons before
   the welcome has gone drops it. Waiting for the welcome does not count toward the warning or the
   removal (§6).
3. **The gate channel** holds one message Modbot posts and keeps up to date: the operator's message
   and a **Get in** button. Changing the message or the channel rewrites or moves it.
4. **Get in** answers privately with the steps, each a line and, while not done, a button:
   - **Rules**: **I agree**
   - **VRChat account**: **Link VRChat account** (opens the existing `/link` page)
   - **18+**: "Not verified on VRChat" until VRChat's 18+ mark is on the linked account
   - and **Check** to read the steps again after linking on the page.
5. When the last step is done: the member role, and a private "You're in." The steps are also
   checked once a minute, so somebody who links on the page and never comes back still gets in.
6. Back again after passing once, with the steps still done (an active link, for a gate that needs
   one): straight in, with no steps to repeat.

No explanation text in any of these (CLAUDE.md "controls, not explanations"); the operator's message
is theirs.

### The captcha step, as built (2026-12-05)

The research and the owner's answers are in `.agent/research/captcha-on-join.md`; this is what shipped.

- **A fourth step, Captcha**, off by default (setting `discord_gate_needs_captcha`). **I agree** stays a
  step. The server's own Cloudflare Turnstile site key and secret key sit on the Join gate card; the
  secret is protected like the other secrets and never returned. With the gate On or Watch only the step
  cannot be saved without both keys and a public address (the same rule as the link step).
- **The flow.** **Get in** shows **Captcha: Not done** and a **Solve captcha** button. The button opens
  `/verify#<ticket>` on the operator's Modbot. The ticket is 32 random bytes, stored only as a one-way
  fingerprint, tied to that gate row, valid 15 minutes and once. A new press makes a new one and ends the
  old one. It is only in the private reply, never in the gate channel's message, and it sits after `#`
  so it is not sent in the request address or written to logs; the page posts it to
  `/api/captcha/ticket` (read) and `/api/captcha/answer` (send the widget's token). Both are anonymous.
  The page shows the server's name, the Discord name the ticket is for, and the widget. No Discord sign-in.
- **Checking.** Modbot sends Cloudflare the token and the secret key and nothing else: no address, no
  member detail. Neither the token nor the member's address is stored. A pass sets `captcha_passed_at`
  and wakes the pass check; with every step done the member gets the role.
- **Limits.** 10 tickets an hour per row, 5 checks per ticket, plus one site-wide cap set well above a
  real rush. No rule per address. Failing never removes anybody: only **Remove after** does.
- **Cloudflare unreachable or the secret key refused.** Nobody passes by themselves, and time at the gate
  stops counting (as when VRChat checks fail). Health shows **captcha not set up** or **captcha check
  failing**. The failure clears when a later check works, on saving the captcha settings, or after an
  hour (a refused secret key only on a working check or new keys).
- **Rejoining** after a pass skips **I agree** but solves the captcha again (owner, Q4).
- **Staff.** The At the gate card shows the Captcha step and the tries; **Let in** is the way in for
  anybody the captcha shuts out. The pass fact lists `captcha` among its steps; there is no fact for a
  failed try.
- **Watch only** asks nobody to solve it, so it cannot measure the captcha.
- Not stopped: a real person who means harm, a paid solving service, an alt account or somebody banned
  coming back. Those need the link or 18+ steps, or a later account-age or ban-evasion check.

## 5. The steps

| Step | Done when | Cost |
|---|---|---|
| **I agree** | The button is pressed | Nothing |
| **Link VRChat account** | An active `discord_account_link` exists for the Discord id | The existing bio-code check and its limits |
| **18+ on VRChat** | The linked VRChat account has the 18+ verified flag (the one the 18+ role follows) | Nothing new |

Each server picks its steps (owner, Q1: C). **I agree** is always one of them; 18+ needs the link
step. A server that is not set up for linking cannot save the link step.

## 6. Not finishing

**Remove after** is the operator's (owner, Q2), with **Never** among the choices.

- **A real warning, halfway.** At half the removal time the bot DMs: "You have not finished
  getting in to **server**. Get in by <time>, or you will be removed." with **Get in**. DMs closed:
  one mention in the gate channel. The warning counts only once it was **delivered** (the DM sent,
  or with DMs closed the mention posted); anything else is tried again next pass, and nobody is
  removed before a delivered warning. Removal comes no sooner than the warning window after it: half
  the removal time, at least 5 and at most 10 minutes (10 for every choice offered). No clock and no
  warning while removal is Never.
- **Changing Remove after** (review, 2026-10-02): everybody waiting goes back to no later than
  halfway and loses their warning, so the next pass warns them again with the new time. Nobody is
  past the deadline at the moment of saving. Removal set to Never clears the time counted.
- Removal is a **kick**, never a ban: they can come back. Discord's audit log says "Modbot: did not
  finish the join gate".
- **A live look first.** Just before a kick the bot reads the member from Discord (REST, not the
  stored list) and does not kick when they now hold the member role (closed as let in), are a bot,
  the owner, a Modbot staff account's Discord, or hold a role with Administrator, Kick Members, Ban
  Members, Manage Server, Manage Roles or Timeout Members (closed as not gated), or have left; nor
  when they have done every step and, live, accepted Discord's rules (the stored list was behind:
  the row stays open, marked as through the rules, and the next pass gives the role). The At the
  gate list's earliest removal follows the same rules: never sooner than the warning window after
  a warning that reached them, and empty in Watch only, when removal is Never, and while a
  welcome is still waiting to be sent. This
  is also why removals need not wait for the member list to be read again after a restart: the
  stored list is never what a kick is decided on.
- **Discord refuses a kick** (they outrank the bot, or Kick Members is missing): the row closes as
  "can't remove" with one **Could not remove at the join gate** fact, and is not tried again.
- **Time counts only while the hold-up is theirs.** Each open entry keeps the minutes it has been
  counted. A pass adds the minutes since the last pass, at most two, and only when:
  - the bot is connected (a pass needs a ready session at all);
  - the bot can give the member role: no refusal in the last ten minutes, and the bot's stored role
    list does not say it cannot assign it (a refusal nobody tried again since ages out, so a fixed
    role is found without anybody having to finish first);
  - VRChat is answering, for a gate with the link step (no rate-limit stop in the last hour);
  - linking is set up, for a gate with the link step;
  - the person's welcome is not still waiting its turn (§4);
  - the person has steps left to do (somebody done and waiting on a hold is waiting on staff).
  A Modbot down for a day counts as two minutes. Nobody is removed while Modbot is the reason.
- **Runaway guard and pacing.** At most 10 removals in any minute and 30 in any hour, counted in
  rolling windows rather than per pass (a pass can be woken more often than once a minute). Past 30 in
  an hour the gate says so on Health and stops removing until the hour has passed. Member roles: at
  most 25 in any minute, shared by the pass and Get in presses; a press over the limit is told it
  will be let in shortly, and the pass does it.
- **Settings saves run alone.** A save takes the gate's lock, so it waits for a running pass and no
  pass starts until it is done; the pass reads the settings only after taking the lock.

## 7. What staff see

- **Discord → Members** opens with an **At the gate** card while the gate is not off: who is
  waiting, joined when, which steps are done, when they will be removed (or "would be", in Watch
  only), and **Let in** and **Remove** (both need **Manage the join gate**, a new permission; seeing
  the card needs See members). The card also says whether new joiners are held, with **Hold new
  joiners**, **Lift hold** and, when allowed, **Pause invites**.
- **Giving the member role by hand in Discord counts as let in.** Modbot sees the role arrive and
  closes the entry as "Let in in Discord".
- Facts, which event channels and the audit log can show: **Passed the join gate**, **Let in at the
  join gate**, **Removed at the join gate**, **Warned at the join gate**, **New joiners held**,
  **Hold lifted**, **Discord invites paused**.
- Health (the Discord bot card) says when the gate cannot do its job: the member role cannot be
  given, the gate message cannot be posted, removals stopped by the runaway guard.

## 8. Join spikes

The trigger is the existing **People joining Discord** alert watcher, which compares the hour with the
same hour on past days (no fixed number, as the alerts design requires). The alert itself is posted
as before, and the gate keeps handling people as usual (owner, Q4). Protection is not automatic
unless the operator asks for it:

- **Hold new joiners on a join spike** on: when the watcher fires, new joiners are held — nobody gets
  the member role by themselves until staff lift the hold. With **Allow pausing invites** on as
  well, Modbot also pauses the server's invites through Discord's incident actions for 24 hours, the
  most Discord allows ([docs][guild]).
- Off (the default): the alert's Discord post carries **Hold new joiners**, and **Pause invites**
  when allowed. Staff press them.
- **Lift hold**: on the bot's reply after a hold in Discord, and on the At the gate card. The Join
  gate card says whether new joiners are held. Lifting lets everyone who is done in on the next
  pass. Changing the gate's mode ends a hold too.

A press in Discord is taken as the Modbot account that proved that Discord account (accounts and
access §4.6), and needs **Manage the join gate**; anybody else is told so. Every hold, lift and pause
is a fact naming who did it, or "join spike" when it was automatic. Removals keep running during a
hold for people with steps left, as they would without one.

## 9. Running beside the old captcha bot

1. **Watch only**: Modbot records who joined, which steps they did not do, when it would have warned
   and removed them, and whether they got the member role from somebody else — and does nothing in
   Discord: no DM, no gate message, no role, no kick, no hold. The old bot keeps working. The At the
   gate card shows "Would remove" beside each person.
2. **On**: point the gate at the same member role the old bot gives, then turn the old bot's
   verification off in its own dashboard. Remove its "Needs to do Captcha" role and the `do-this-now`
   ping bot.
3. Turning the gate off stops Modbot at once; nobody loses a role. Entries made under one mode are
   closed when the mode changes, so Watch only never turns into removals.

## 10. When things fail

| Failure | What happens |
|---|---|
| Modbot or the bot is down | New joiners stay in the gate channel. Nobody is let in, nobody is removed, and the time does not count (§6). On reconnect a pass reads the stored member list: anybody who joined after the gate went on and has no member role and no entry gets one, from that moment |
| Bot loses Manage Roles, or the member role moves above the bot's | No one can pass; time stops counting; Health says why; staff can still let people in by hand in Discord |
| VRChat checks failing | Time stops counting for a gate with the link step |
| Gate channel deleted or unreadable | Health says so; DMs still carry the button |
| Server Members intent refused | The gate cannot see joins or roles: Health says the intent is off, which it already does |

Chosen by the owner (Q3: A): people wait rather than walk in, and staff giving the role by hand
counts as let in.

## 11. Permissions, Discord limits, privacy

**Bot permissions** (`DiscordInvite.PermissionsFor`, only while the gate is On; Watch only asks for
nothing, so the invite link is opened again when the gate goes On): Manage Roles (the
bot's role above the member role); View Channels, Send Messages, Embed Links and Read Message History
in the gate channel (the message is fetched by id before each rewrite); Kick Members while **Remove
after** is not Never; Manage Server only while **Allow pausing invites** is on. **Intent:** Server
Members, already asked for.

**Modbot permission:** **Manage the join gate** (bit 51): let somebody in, remove them at the gate,
hold, lift the hold, pause invites. Not in the built-in Moderator or Viewer roles; Administrator holds
it. Changing the gate's settings is Change settings, as for every other card.

**Discord limits:**

- 50 requests a second for the whole bot, plus per-route limits; 10,000 refused requests (401, 403,
  429) in 10 minutes gets the bot's address blocked ([docs][rates]). A refused role change stops time
  counting and is not retried until the next pass; at most 10 removals and 25 role changes in any
  minute (§6).
- A button press is deferred at once, as every Modbot button is; the steps are read from stored rows.
- DMs to strangers are what spam looks like: one welcome per join, paced (§4), and one delivered
  warning. A welcome that failed is not tried again; a warning that failed is, and a second one comes
  only when the removal time changes.
- **Checked during the test, not from docs:** whether a role can be given to a `pending` member (the
  gate waits for `pending` to be false either way), and whether a member held by verification level
  "in the server 10 minutes" can press buttons.

**What is stored** (`discord_gate_entry`, one row per person per time through the gate): Discord id
and name, when they joined, Watch only or not, when their welcome went out (or they first pressed a
button), when they agreed, minutes counted, when they were warned, whether Discord said they had not accepted the rules when they joined, how it ended (passed, let in, let in in Discord, removed, could not remove, not gated,
left, gate changed) and when, who let them in or removed them, the last problem. Nothing about the person beyond what linking already keeps.
With the captcha step: when they passed it (`captcha_passed_at`), how many tries they made, and for the
current link a one-way fingerprint, its expiry and its try count, plus the count and start of the
current hour's links (for the limit). Never the link itself, the member's address or the Cloudflare token.
The warning facts take the short retention class; the rest are moderation history.
`WhatModbotKeeps` and the `/me` docs gain one line, "Whether you got in through the server's join
gate, and when". The privacy policy on modbot.co lives outside this repository and needs the same
line.

## 12. The owner's answers (2026-10-02)

1. **Q1 Steps:** C. Each server picks: agree, plus optionally link VRChat, plus optionally 18+.
   Thy Kingdom would start on agree only.
2. **Q2 Not finishing:** the removal time is a per-server setting with Never; a warning before
   removal (halfway, §6); nobody removed while Modbot is the reason.
3. **Q3 Modbot down:** A. Joiners wait; nobody let in or removed; a role given by hand counts.
4. **Q4 Join spike:** alert as before; protection is a setting, off by default; otherwise buttons on
   the alert; a clear Lift hold; the buttons need a Modbot permission and are recorded.

## 13. What else changes

- Docs: `discord/join-gate.mdx`; the `bot-setup.mdx` permission table; `roles-and-permissions.mdx`;
  `WhatModbotKeeps` and the matching docs list.
- `LinkPrompt` stays as it is while the gate is off. While the gate is on, the gate's DM replaces it.

[guild]: https://docs.discord.com/developers/resources/guild
[rates]: https://docs.discord.com/developers/topics/rate-limits
[linked]: https://docs.discord.com/developers/resources/application-role-connection-metadata
[rules]: https://support.discord.com/hc/en-us/articles/1500000466882-Rules-Screening-FAQ
[apply]: https://support.discord.com/hc/en-us/articles/29729107418519-Server-Member-Applications
[raid]: https://support.discord.com/hc/en-us/articles/17439993574167-Activity-Alerts-Security-Actions
[onboard]: https://discord.com/blog/community-onboarding-welcome-your-new-members
