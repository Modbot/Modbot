# Captcha for new Discord members

- **Date:** 2026-12-02
- **Kind:** research and a recommendation. No product code changed. Nothing here is built.
- **Question:** can Modbot take over the separate captcha bot on the server?

## Short answer

Yes. Most of it is already built: the **join gate** does everything a captcha bot does except the
captcha itself. Add one more step to it, **Captcha**, solved on a Modbot web page, using
**Cloudflare Turnstile** with keys the operator pastes in. Do not build a second join flow.

A captcha raises the price of automated joining. It does not stop a person, a paid solving service
or an alt account. Keep Discord's verification level, Raid Protection and the gate's spike hold.

**Assumptions checked:**

- "Modbot has nothing for this yet": **wrong**. The join gate shipped (on `master`).
- "Discord cannot do it itself": partly right. Discord asks joiners for a CAPTCHA only for about an
  hour after it detects a raid (support article, read through search snippets only).
- Not checked: whether the gate is switched on (even Watch only) on Thy Kingdom's live site; which
  captcha bot is used there and how it behaves; anything against live Discord.

## 1. What Modbot has today

Since written: welcomes are now paced and any failed welcome DM gets the gate-channel mention
(section 4, gaps 1 and 2, closed).

### Join gate

| Piece | Where |
|---|---|
| Design, including running beside an old captcha bot (§9) | `.agent/specs/2026-10-02-discord-join-gate-design.md` |
| Docs page; says "It is not a captcha" | `docs/content/docs/discord/join-gate.mdx:10` |
| Join handling: row, exemptions, welcome | `src/Modbot.Discord/Gate/JoinGate.cs:147` |
| Welcome: DM with **Get in**, gate-channel mention when DMs are closed | `JoinGate.cs:1043` |
| Button presses, role given | `JoinGate.cs:473` |
| Steps (agree, link, 18+) and "are they done" | `JoinGate.cs:979`, `:984`, `:1179` |
| Warning, kick, time counted only while it is their hold-up | `JoinGate.cs:233` (pass), `:1061` (warn), design §6 |
| Pass every minute | `src/Modbot.Discord/Gate/JoinGateService.cs` |
| Join spike: hold, pause invites | `JoinGate.cs:1304` |
| Catch-up after downtime (25 a pass) | `JoinGate.cs:1340` |
| Stored row per person per join | `src/Modbot.Core/Data/Entities/DiscordGateEntry.cs` |
| Audit facts `discord.gate.*` | `src/Modbot.Core/Data/Entities/FactType.cs:308-329` |
| Settings card, At the gate card, `/gate` | `JoinGateCard.tsx`, `AtTheGateCard.tsx`, `src/Modbot.Discord/Commands/GateCommand.cs` |

Limits already in it: 25 role gives a minute, 10 kicks a minute, 30 kicks an hour, 200 rows a pass.
Members who joined before the gate went on are never gated. Watch only runs beside the old bot.

### Web pages a member can use without a Modbot account

- `/link` signs a member in with Discord (OAuth, `identify` only, state + PKCE):
  `src/Modbot.Api/Features/DiscordLink/DiscordLinkEndpoints.cs:72-182`,
  `DiscordOAuth.cs:61`, cookies `LinkCookies.cs`. Rendered by `src/Modbot.Web/src/App.tsx:352`.
- Linking needs the Discord application's client id, secret and the public address. It then needs a
  VRChat bio code (`.agent/specs/2026-09-15-discord-account-linking-design.md` §3).
- Single-use hashed links already exist for staff password resets:
  `src/Modbot.Api/Features/Users/OneTimeLinkService.cs:134`.
- One `index.html` serves every path (`src/Modbot.Server/Program.cs:595`), `noindex`, one set of
  preview tags (`src/Modbot.Web/index.html:5`, `:34-44`).
- Anonymous-endpoint limits are hand-made, e.g. `LinkCheckLimit.cs` (30 a minute, whole deployment).
- The server configures no forwarded headers (no match in `Modbot.Server` or `Modbot.Api`), so
  behind a proxy the request address is likely the proxy's. Not tested on the live site. A per-IP
  limit must not be trusted until it is.

### `/verifyaccount`

Not a member flow. It proves a **staff** account's Discord with a code
(`src/Modbot.Api/Features/Auth/Account/DiscordConnectEndpoints.cs:48`). Nothing to reuse here.

### Related

- Welcome after the gate: `.agent/specs/2026-10-12-smart-welcome-design.md`.
- Gate buttons for staff: `.agent/specs/2026-10-01-acting-from-discord-design.md` §10.
- VRChat join requests (`2026-09-18-join-requests-design.md`) are the VRChat group, not Discord.

## 2. Captcha options

| Option | Cost | What is sent to whom | Accessibility / no-JS | Against bots today | Setup |
|---|---|---|---|---|---|
| **Cloudflare Turnstile** | Free: 20 widgets, 10 hostnames each, unlimited challenges | Member's IP, TLS fingerprint, browser string, site key to Cloudflare; Cloudflare says it is controller for improving bot detection | Says WCAG 2.2 AA; usually no puzzle. Needs JS | Good against cheap scripts; browser-patching tools and paid solvers get through | Site key + secret, hostname listed. Domain need not be on Cloudflare |
| **hCaptcha** | Free tier $0 (pricing page states no cap; other pages disagree); Pro $99-139 a month | IP, browser and device details, times to hCaptcha (US) | Picture puzzles on free; text challenge option and an accessibility cookie people must sign up for; ad blockers can break the cookie. Needs JS (assumed) | Similar; solvers are cheap | Site key + secret |
| **Google reCAPTCHA** (now "Google Cloud Fraud Defense") | 10,000 checks a month free per organisation, then billing | Browser and behaviour signals to Google; since April 2026 Google is processor, the operator controller | Checkbox falls back to puzzles; needs JS (assumed) | Image puzzles solved by software | Google Cloud project; heaviest |
| **Self-hosted proof of work** (ALTCHA, Cap) | Free (ALTCHA MIT, Cap Apache 2.0) | Nothing leaves Modbot | ALTCHA says WCAG 2.2 AA (their claim); no puzzle. Needs JS | Weak: only costs computer time, which attackers have more of | No keys. No official .NET library for ALTCHA; Cap needs its own container |
| **Self-made picture or code captcha** (could stay inside Discord: private picture + pop-up box) | Free | Nothing new | Bad: unusable with a screen reader unless there is audio. No web page, no JS | Poor: software reads distorted text better than people | None; Modbot draws pictures |
| **Discord's own** (verification level, rules screening, onboarding, Raid Protection) | Free | Only Discord | Discord's own | Rules screening and onboarding are not captchas; Raid Protection's captcha only during a raid | Discord settings |

No option here works without JavaScript except the in-Discord one.

**Pick: Turnstile.** Free, no domain move, mostly no puzzle, one server-side check. Price of it:
every joiner's browser talks to Cloudflare, so `WhatModbotKeeps` and the privacy policy on
modbot.co need a line. Put the check behind one small interface so another provider can be added.
Cloudflare's terms on what a site's privacy notice must say were **not** read; read them first.

Turnstile server check: token lasts 300 s, single use (repeat answers `timeout-or-duplicate`, but
two requests at the same instant can both pass, so Modbot must mark the row done itself).

## 3. The flow

1. Join. The gate makes a row and sends the DM with **Get in** (as today; since 2026-12-05 paced,
   and a DM that fails for any reason gets the mention, closing gaps 1 and 2 of section 4). DMs
   closed: one mention in the gate channel. The channel's standing **Get in** button works either way.
2. **Get in** answers privately: Rules, and now **Captcha: Not done**, with a link button.
3. The link holds a random one-person ticket: stored hashed, tied to this gate row, 15 minutes,
   single use. A new press makes a new one and ends the old one. The ticket is only ever in the
   private reply, never in the standing channel message.
4. The page (`/verify`) shows the server's name, the Discord name the ticket is for, and Turnstile.
5. Modbot checks the token with Cloudflare, marks the row, wakes the pass. If every step is done:
   member role. The page says "Done".
6. Not finishing: the existing warning, kick and **Remove after**. Nothing new.
7. Retries: unlimited new tickets, with limits (below). Failing the captcha never kicks by itself.

**Do we also ask for Discord sign-in on that page?** The private ticket already says who it is.
Sign-in stops somebody sending their link to another person to solve; that gains an attacker little
(they could as easily pay a solving service) and costs every real member an extra screen, often on
a phone. Recommended: no. It is question Q3.

**Existing members:** left alone, as the gate does now. Anybody who passed before and comes back
already skips "I agree" (design §4, item 6); whether they skip the captcha is Q4.

**Moderators see:** the At the gate card gets the Captcha step; **Let in** still works (it is the
way in for anybody the captcha shuts out). Facts: the pass fact lists `captcha` in its steps. No
fact per failed try; keep a count on the row and show it on the card.

**When things fail:**

- Cloudflare unreachable, or the keys refused: nobody passes by themselves; time stops counting (as
  it does when VRChat checks fail); Health says so.
- Keys or public address missing: the step cannot be saved, as the link step cannot today.
- Modbot down: unchanged, joiners wait.
- The member cannot solve it: the page and reply say "Ask the server's staff to let you in."

## 4. Abuse and limits

### Discord limits (looked up per CLAUDE.md, foundation §4.3.4)

`RateLimitOptions.cs` and the §4.3.4 table are VRChat only; Discord is handled by Discord.Net plus
the gate's own caps.

| Limit | Value | Source |
|---|---|---|
| All requests | 50 a second per bot | [rate limits](https://docs.discord.com/developers/topics/rate-limits) |
| Refused requests (401, 403, 429) | 10,000 in 10 minutes blocks the address | same |
| Role add, DM, kick | No published number; per-route headers only | same |
| Opening DMs too fast | Error 40003; no published number or wait | [error codes](https://docs.discord.com/developers/topics/opcodes-and-status-codes) (search snippet) |

A captcha adds **no** Discord requests beyond what the gate already does. Keep the existing caps.

### Gaps found in today's gate that a raid would hit

Read from the code, not tried. Gaps 1 and 2 were closed on 2026-12-05 by pacing the welcomes (one
every 10 seconds, with a mention for any DM that fails); they are described here as they were.

1. **Welcome DMs are not paced.** `JoinedAsync` sends one per join at once (`JoinGate.cs:147`,
   `:1043`). Hundreds of joins is how a bot meets 40003 or gets flagged. Pace them, or send no DM
   during a hold or spike and let the channel button do the work.
2. **A DM that fails for another reason has no fallback** (`JoinGate.cs:1043`): only "DMs closed"
   gets the mention. The standing channel button and the halfway warning cover it, if Remove after
   is set.
3. **Raid clean-up is slow on purpose.** 30 kicks an hour means 500 bots take most of a day. They
   see only the gate channel meanwhile. Discord's own tools or a ban list are the fast way out.
4. **The gate channel must not allow messages** from `@everyone`, or unpassed bots can post there.
   Worth checking on the server and saying on the docs page.

### The captcha page

| Risk | Answer |
|---|---|
| Link shared or replayed | One-person, single-use, 15-minute ticket, stored hashed; dies when the row closes |
| Guessing tickets | 32 random bytes; wrong tickets answered all alike |
| Hammering the open endpoint | Per-row limit (e.g. 10 tickets an hour, 5 checks per ticket) plus a whole-site limit set well above a real rush, so a raid cannot lock real members out. No per-IP rule until proxy addresses are proved |
| Token replay | Cloudflare's single use plus Modbot's own "ticket used" mark in one update |
| Paid solvers / AI | Roughly $0.5-3 per 1,000 solves for common captchas (sellers' claims, not verified). Not preventable; the 18+ or link steps cost an attacker far more |
| Alt accounts, ban evaders | Captcha does nothing. Later and separate: minimum account age, link step, ban-evasion check |
| Raid of many joins | Gate role cap (25 a minute) and spike hold already apply |
| Ticket in a web address ending up in logs | Put it after `#`, which browsers do not send; the page posts it |
| Link previews | The ticket sits in a private reply, which no crawler is meant to read; the page keeps the single generic preview |

Do not keep the member's IP or the Cloudflare token.

## 5. Recommended design

- New gate step **Captcha** (setting `discord_gate_needs_captcha`), off by default. **I agree**
  stays a step.
- Turnstile site key and secret on Settings → Discord; secret protected like other secrets.
- New anonymous page `/verify` and two endpoints (read ticket, submit token). Public address needed.
  No Discord sign-in, no VRChat linking needed.
- New columns: `captcha_passed_at`, ticket hash, ticket expiry, tries.
- Watch only records who would not have passed, with no DM, as today. Note: in Watch only nobody
  is asked to solve it, so it cannot measure the captcha; it measures joins and removals.
- No explaining text on the page (CLAUDE.md): heading, the name, the widget, "Done" or what failed.

### Build chips

| # | Chip | Size |
|---|---|---|
| 1 | Gate: pace welcome DMs and give a failed DM the channel mention (useful without any captcha) | small |
| 2 | Captcha step in the gate: columns, settings, tickets, endpoints, the Turnstile check behind an interface, Health, time not counted when it fails | medium |
| 3 | The `/verify` page, phone width first; the link button in **Get in** | small |
| 4 | Settings card fields, At the gate column, docs (`join-gate.mdx`, bot setup, what Modbot keeps) | small |
| 5 | Switch-over on the live server: Turnstile keys, On, old bot off, old roles removed (user's hands, with a checklist) | small |

2-4 touch the same files, so one after another; 1 can go first.

### Test notes

Cloudflare publishes dummy Turnstile keys that always pass or fail, so localhost can be tested
without real keys. The Discord side cannot be tested on localhost (no Discord there).

## Open questions for the user

| # | Question | A | B | C | Suggest |
|---|---|---|---|---|---|
| Q1 | Which captcha? | Cloudflare Turnstile (free, joiners' browsers talk to Cloudflare) | Self-hosted proof of work (private, weak) | hCaptcha (picture puzzles) | A |
| Q2 | Where do joiners solve it? | A Modbot web page | A picture code inside Discord (no browser, bad for screen readers, weak) | | A |
| Q3 | Also sign in with Discord on that page? | No, the private link is enough | Yes, every time | | A |
| Q4 | Left and rejoined, passed before? | Solve it again | Skip it | Skip if passed in the last 30 days | A |
| Q5 | Joiners also still do "I agree"? | Yes, as now | No, captcha alone | | A |
| Q6 | How long to finish before removal (old bot setup reviewed: 30 minutes)? | 30 minutes | 24 hours | Never remove | A |
| Q7 | Fix the DM-burst gap first (chip 1)? | Yes | With the captcha | No | A |

Also worth telling us: is the join gate switched on on the live site now, and what does the current
captcha bot show people?

## Not verified

- hCaptcha's free limit and whether any provider works without JavaScript.
- Discord's Developer Policy text on DMs and sharing data (page would not load).
- Cloudflare's and ALTCHA's accessibility claims are the makers' own.
- Cloudflare's privacy-notice terms.
- The live site, live Discord, and the captcha bot in use.

## Sources

- Turnstile: [overview](https://developers.cloudflare.com/turnstile/),
  [server check](https://developers.cloudflare.com/turnstile/get-started/server-side-validation/),
  [plans](https://developers.cloudflare.com/turnstile/plans/),
  [privacy](https://www.cloudflare.com/turnstile-privacy-policy/)
- hCaptcha: [pricing](https://www.hcaptcha.com/pricing),
  [accessibility](https://www.hcaptcha.com/accessibility),
  [accommodation](https://www.hcaptcha.com/learning/accessibility/hcaptcha-accessibility/),
  [privacy](https://www.hcaptcha.com/privacy), [docs](https://docs.hcaptcha.com/)
- reCAPTCHA: [billing](https://docs.cloud.google.com/recaptcha/docs/billing-information),
  [FAQ](https://docs.cloud.google.com/recaptcha/docs/faq)
- Self-hosted: [ALTCHA](https://altcha.org/open-source-captcha/),
  [ALTCHA code](https://github.com/altcha-org/altcha), [Cap](https://capjs.js.org/)
- Bots against captchas: [2024 paper](https://arxiv.org/html/2409.08831v1),
  [2023 study, summary](https://www.schneier.com/blog/archives/2023/08/bots-are-better-than-humans-at-solving-captchas.html)
- Discord: [rate limits](https://docs.discord.com/developers/topics/rate-limits),
  [raids](https://support.discord.com/hc/en-us/articles/10989121220631-How-to-Protect-Your-Server-from-Raids-101)
