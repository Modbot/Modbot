# Outside access: limits, risk warning, owner's page (issues #6, #18, #19)

Plan only. Written 2026-12-05 against `staging` at 302beba0c. Nothing in the code was changed.

## Goal

Everything Modbot answers without a sign-in gets (1) a per-visitor request limit and a size cap, and a log line when
it refuses (#18); (2) a short risk warning the owner must accept before any feature that opens the site to the
internet can be turned on, recorded in the audit log, and taken back (#6); (3) one owner's page that shows what
answers without a sign-in, which tokens and keys are set, who has staff accounts and keys, and when each key was
last used (#19). All three read from ONE list of outside-facing things, kept in code, so a new one cannot be added
without showing up in the limits, the warning and the page.

## The endpoint table (step 1 of #18, done)

Found by searching every `AllowAnonymous`, every `Map*` file with no `RequireAuthorization`/`RequiresFlag`, the
host's `Program.cs`, health checks, OpenAPI/Scalar and the static/fallback routes. Self-hosted app only
(`Modbot.Server` + `Modbot.Api`). `Modbot.Cloud`, `Modbot.My`, `Modbot.Landing` are the project's own sites, not the
owner's; they already have `ClientAddress` and are out of scope.

"Visitor limit" = a per-address limit. "Size cap" = a body cap set by the endpoint. Kestrel's default body cap
(30 MB) applies to everything; no `ConfigureKestrel` exists (Program.cs:548-595 has none).

| # | Group | Routes (method path) | File:line | Who it really needs | Protected today |
|---|---|---|---|---|---|
| 1 | Version | GET /api/version | ApiSurface.cs:519 | nobody | nothing |
| 2 | Sign-in | POST /api/auth/login | LoginEndpoint.cs:26 | password | slowdown per name and address (LoginHandler.cs:30); no size cap |
| 3 | Sign-out | POST /api/auth/logout | LogoutEndpoint.cs:25 | cookie | nothing |
| 4 | Private calendar feed | GET /api/calendar/feed/{token}.ics | CalendarEndpoints.cs:1435,1460 | secret link | the token only; no limit; DB read per call |
| 5 | Event join link | GET /api/calendar/join/{id} | CalendarEndpoints.cs:1469,1477 | event id | nothing |
| 6 | Public calendar feed | GET /api/calendar/public.ics | PublicCalendarFeed.cs:114,140 | nobody (switch) | 404 when off; cached + ETag; DB read for the switch per call; no limit |
| 7-26 | Companion (20 routes) | POST pair; GET time; POST events; GET context, user/{id}, picture/{id}, alerts (long wait), ws, poll; POST heads-ups, heads-ups/{id}/clear, clip-requests/{id}/clip, clip-requests/{id}/answer; DELETE device; GET chat; POST chat/messages; GET feedback; POST feedback/tidy, feedback; POST problem-avatars | CompanionApi.cs:117-425 (AllowAnonymous at 135,152,176,194,206,223,240,260,274,290,302,320,332,346,357,369,382,395,407,425) | device token checked inside (DeviceAuthenticator.cs:59); pair needs a code | pair: slowdown per address (PairHandler.cs:90, PairingSlowdown). Clip upload: size cap (ClipRequestEndpoints.cs:69). Rest: no limit, no size cap |
| 27 | Demo | GET /api/demo | DemoEndpoints.cs:69 | nobody | nothing |
| 28-29 | Captcha page | POST /api/captcha/ticket, /answer | CaptchaPageEndpoints.cs:84 | ticket in body | per link 30/min and shared 600/min (CaptchaPageLimit.cs), 5 checks per link and 10 links an hour (CaptchaTickets.cs:58); token length check; no per-address limit (by design: address not kept); no body cap |
| 30-36 | Discord link page | GET /api/discord-link, /sign-in, /callback; POST /vrchat, /check, /unlink, /sign-out | DiscordLinkEndpoints.cs:72-77 (routes 79,94,117,190,233,324,349) | cookie / Discord sign-in | /check: 30/min across everyone (LinkCheckLimit.cs:15); rest nothing |
| 37-38 | Live sockets | GET /api/events/ws, GET /api/live/ws | EventEndpoints.cs:100,181; LiveStreamEndpoints.cs:135 | API key checked once socket opens | 5 open connections per caller (EventSocketOptions.cs:42), after sign-in |
| 39-41 | MCP well-known | GET /.well-known/oauth-authorization-server, oauth-protected-resource, oauth-protected-resource/mcp | McpOAuthEndpoints.cs:94,98,102 | nobody (switch) | 404 when off (McpSwitch.cs); no limit |
| 42-45 | MCP sign-in | POST /mcp/register, GET /mcp/authorize, POST /mcp/token, POST /mcp/revoke | McpOAuthEndpoints.cs:108,112,116,120 | register: nobody; others: code/secret | register: redirect and name caps, old unused clients swept (line 230); no limit, no body cap, a DB write per call |
| 46-53 | Setup wizard (8 routes) | GET /api/onboarding/status; POST administrator, integrations, vrchat, connection-test, group, complete; GET groups | StatusEndpoint.cs:39; CreateAdminEndpoint.cs:13; IntegrationsEndpoint.cs:13; VerifyVRChatEndpoint.cs:13; TestConnectionEndpoint.cs:13; SelectGroupEndpoint.cs:13,34; CompleteEndpoint.cs:31 | setup code, then a signed-in owner (OnboardingAccess.cs:111) | the access filter; NO slowdown on wrong setup codes; no size cap. The connection test and VRChat step call out to other services |
| 54-57 | VRChat proxy (4 methods, one path) | GET/POST/PUT/DELETE /api/proxy/vrchat/{**path} | VRChatProxyEndpoints.cs:55-60 | API key, or any VRChat cookie of the caller's own | 404 when off; 401 before the body is read; body cap 1 MiB (line 51); the VRChat gate's own pacing (global, not per visitor). A visitor with their own cookie is a free relay to VRChat |
| 58-59 | Server info | GET and OPTIONS /api/server | ServerEndpoint.cs:102,116 | nobody | nothing |
| 60-61 | Bluesky sign-in | GET metadata, GET callback | BlueskyOAuthEndpoints.cs:70,143 | state checked | nothing |
| 62-63 | Supporter webhooks | POST Ko-fi, POST Patreon | KofiWebhookEndpoint.cs:102; PatreonWebhookEndpoint.cs:105 | secret in the message | size cap (MostBytes, lines 64-65); secret check; 404 when off; no limit |
| 64-69 | Links by token (6 routes) | GET/POST /api/join/{token}; GET/POST /api/reset/{token}; GET/POST /api/auth/forgot-password | InviteEndpoints.cs:174; ResetEndpoints.cs:47,111 | random token | forgot-password POST: slowdown (ResetEndpoints.cs:139); rest nothing |
| 70-71 | Health | GET /health/live, /health/ready | HealthEndpoints.cs:25,27 | nobody | nothing; ready makes a DB check per call |
| 72-73 | API reference | GET /api/openapi/{name}.json, /api/reference | Program.cs:583-585 | nobody | nothing; the JSON is built per call |
| 74-75 | The app itself | static files, fallback to index.html | Program.cs:590-595 | nobody | nothing |

Total: 75 routes in 18 groups answer without a sign-in.
- 3 have a per-visitor slowdown: login, forgot-password POST, pair.
- 3 have a limit that is global, not per visitor: captcha ticket, captcha answer, link check.
- 6 have only a size cap: Ko-fi, Patreon, the 4 proxy methods (and clip upload, counted inside Companion).
- That leaves 63 with neither (a few of them, e.g. companion routes, refuse a bad token cheaply, but still read the
  database or hold a connection first).
These counts come from reading the code; step 2's test replaces them with a checked list (the test lists every
anonymous route in the running app and fails if one is missing from the list).

Not anonymous, checked: `/mcp` itself (own scheme + `UseAiChat`), `/api/events/poll` (RequireAuthorization),
`/api/health/gate` (signed in), every other `/api/...` group (RequireAuthorization or RequiresFlag).

## What exists today

- No ASP.NET rate limiter anywhere (`AddRateLimiter`, `RequireRateLimiting`: no hits in `src`). The only limits are
  hand-written, in memory, using `IModbotClock`: `AttemptSlowdown` (LoginSlowdown, ForgotPasswordSlowdown,
  PairingSlowdown; never locks out; doubles the wait to 20 s), `CaptchaPageLimit`, `LinkCheckLimit`,
  `EvidenceViewThrottle` (signed in), `EventConnections` (5 per caller).
- No forwarded-address handling in `Modbot.Server` or `Modbot.Api`: no `UseForwardedHeaders`, no
  `ASPNETCORE_FORWARDEDHEADERS_ENABLED`. Every address read is `Connection.RemoteIpAddress`
  (LoginHandler.cs:30, PairHandler.cs:90, ResetEndpoints.cs:148). Behind Railway or Cloudflare every visitor is the
  proxy: one shared sign-in count and one shared pairing count already today (PairingSlowdown's own comment says so).
- A correct reader exists twice, in `Modbot.Cloud/Common/ClientAddress.cs` and `Modbot.My/Common/ClientAddress.cs`
  (Cloudflare ranges, right-most `X-Forwarded-For`). It trusts the header always, which is right for those sites and
  wrong for a self-hosted Modbot with no proxy (anyone could write the header and be a new visitor each call).
- Body caps: each upload endpoint sets `IHttpMaxRequestBodySizeFeature` (11 places); nothing sets a default.
- API keys: `ApiKey` has `Name, Start, Permissions, CreatedByUserId, CreatedAt, ExpiresAt, LastUsedAt, RevokedAt`
  (ApiKey.cs:19-54). LAST USED IS ALREADY STORED, written at most once a minute (ApiKeyAuthentication.cs:82,144).
  Same for MCP grants (`McpConnection.LastUsedAt`, McpAuthentication.cs:105) and companion devices
  (`LastSeenAt`, DatabaseCompanionDeviceStore.cs:141). Staff: `ModbotUser` has `LastLoginAt`, `IsDisabled`,
  `CreatedAt`, roles, VRChat link. Key list endpoint: ApiKeyEndpoints.cs:56-227 (`ManageApiKeys`).
- Secrets are stored encrypted in `Settings` (`*Encrypted` columns: Ko-fi token :934, Patreon secret :947, Patreon
  client :953-965, Turnstile secret, Twitch secret :354, Bluesky key :634, public-instances secret :655, ...).
  Only "is it set" is needed for the page.
- Switches that open the site (all in `Settings`, all written with a `SettingsChanged` fact):

| Switch | Column | Written at | What becomes reachable |
|---|---|---|---|
| MCP server | `McpServerEnabled` (:1409) | McpSettingsEndpoints.cs:80 | /mcp, the 7 sign-in and well-known routes |
| VRChat proxy | `VRChatProxyEnabled` (:1416) | VRChatProxySettingsEndpoints.cs:63 | /api/proxy/vrchat |
| Public calendar feed | `CalendarPublicFeed` (:230) | PublicCalendarFeed.cs:86 | /api/calendar/public.ics |
| Ko-fi | `KofiOn` (:927) | SupporterSettingsEndpoints.cs:185 | the Ko-fi webhook |
| Patreon | `PatreonOn` (:940) | SupporterSettingsEndpoints.cs:188 | the Patreon webhook |
| Join gate with captcha | `DiscordGateMode=On` + `DiscordGateNeedsCaptcha` (:1128,:1157) | DiscordGateSettingsEndpoints.cs:258,264 | the captcha page's two routes (CaptchaPageEndpoints.cs GateAsync) |
| Public address | `PublicAddress` (:1503) | PublicAddressSettingsEndpoints.cs:75; IntegrationsHandler.cs:176 | links in emails and Discord messages carry it |
| Discord account link page | Discord link client saved (confirm exact column in step 7) | DiscordLinkEndpoints.cs (`ClientAsync`) | /link and 7 routes |
| Bluesky sign-in | `BlueskyOAuthSignedIn` (:627) | BlueskySettingsEndpoints.cs | metadata + callback |
| Companion pairing | first pairing code issued | PairingCodesEndpoint.cs | 20 companion routes from other computers |

  Always reachable, no switch: sign-in, forgot-password, invite/reset links, private calendar feed, setup wizard,
  health, API reference, the app. These cannot be "guarded" by a switch; they get limits only, and the warning names
  them as part of the plain fact that the site has an address.
- Audit trail: `AccountFacts.RecordAsync(FactType.SettingsChanged, "settings", Actor.Of(http), json)`; fact types
  live in `FactType.cs` (:588 SettingsChanged). New fact types need naming text in the audit pages (AuditNaming).
- Docs: `docs/content/docs/self-hosting/` (railway.mdx, environment-variables.mdx, index.mdx), `api/` (keys, vrchat-proxy,
  errors), `accounts/staff-accounts.mdx`, `companion/`, `discord/`.

## Design

### Shared foundation (used by all three parts)

1. **Visitor address.** New `VisitorAddress.From(http, mode)` in `Modbot.Shared` (or `Modbot.Core`), built from the
   Cloud/My `ClientAddress`, plus an environment variable `MODBOT_PROXY`:
   - `none` (default): the connection address; forwarded headers are ignored (a stranger cannot pick their own
     address).
   - `railway`: right-most `X-Forwarded-For`.
   - `cloudflare`: as the Cloud site does (Cloudflare range check, then `CF-Connecting-IP`).
   - `one-proxy`: right-most `X-Forwarded-For` (any single proxy the owner runs).
   If the mode is `none` but requests arrive with `X-Forwarded-For`, or every connection comes from one private
   address, the owner's page says "All visitors look like one address. Set MODBOT_PROXY." and limits use a
   stricter shared bucket rather than pretending to tell visitors apart. Replaces the three `RemoteIpAddress` reads.
2. **The list in code: `OutsideAccessList`.** One static list: group key, plain name, routes, which `Settings`
   switch turns it on (or "always"), the limit, the size cap, which secrets it uses. Everything below reads it.
   A test enumerates the app's `EndpointDataSource`, takes every route with `IAllowAnonymous` plus the
   non-endpoint routes (health, static), and fails if one is not in the list. That test is the "rule" the issue
   asks for: a new outside feature cannot ship unlisted.
3. **Our own limiter, not the built-in one.** The standing rule says never read the system clock. ASP.NET's
   `AddRateLimiter` counts with the real clock inside, so it cannot be tested with `IModbotClock`. Write
   `RequestLimit` (a sliding-minute counter per group and visitor, swept like `AttemptSlowdown`, using
   `IModbotClock`) and an endpoint filter `.LimitedTo("group")`. It answers 429 with the API's error shape and a
   `Retry-After`, and never locks anybody out for longer than the window.

### Part 1: limits and caps (#18)

All limits are per visitor address per minute unless said. All are NOT MEASURED (no traffic figures exist); they
are generous floors meant to stop floods, not to ration normal use, and live in one options class so they can be
changed in one place. A visitor whose address is unknown shares one bucket.

| Group | Limit (per visitor) | Body cap | Notes |
|---|---|---|---|
| Sign-in, forgot-password | keep slowdown; add 20/min | 16 KB | slowdown stays; limit catches a spread-out flood |
| Pairing (companion) | keep slowdown; add 10/min | 4 KB | |
| Links by token (join, reset), event join, private feed | 60/min (feed 30/min) | 16 KB | tokens are random; the limit is for load, not guessing |
| Public calendar feed | 30/min | none (GET) | calendar apps poll rarely; answer from cache without the DB read when over |
| Captcha page | keep per link 30/min, shared 600/min, 5 checks per link, 10 links an hour; add 120/min per visitor, kept in memory only | 8 KB | the page's rule that the address is "not kept or passed on" holds: the visitor count is memory only and refusals are logged without an address |
| Discord link page | 60/min; /check keeps the shared 30/min | 4 KB | |
| Ko-fi, Patreon | count only FAILED secret checks: 10 a minute per visitor; plus 300/min per route in total | keep the existing cap | a good webhook is never refused (see Risks) |
| MCP register | 10 an hour | 8 KB | plus at most 200 unused registered apps at once (the table cannot be filled) |
| MCP authorize, token, revoke, well-known | 30/min (well-known 60) | 8 KB | |
| VRChat proxy | no key: 20/min; with a key: 120/min per key; with own cookie: 60/min per visitor | keep 1 MiB | the VRChat gate's pacing stays the real limit on VRChat |
| Companion (after pairing) | 600/min per visitor; bad tokens: 20 a minute then refused | events 256 KB, chat 16 KB, feedback 64 KB, heads-ups 8 KB, clip upload keeps its own | long waits and sockets: at most 20 open per visitor (shared counter with `EventConnections`) |
| Setup wizard | 20/min; wrong setup codes slow down like sign-in (new `SetupCodeSlowdown`, no lockout) | 16 KB | the wizard has no wrong-code slowdown today |
| Bluesky sign-in | 20/min | none | |
| Version, server info, demo, health, API reference | 120/min | none | health/ready answered from a 5-second cache |
| The app (static files, index.html) | 600/min | none | a page load fetches many files |

Cross-cutting:
- Default body cap for the whole host: 1 MiB (`Kestrel.Limits.MaxRequestBodySize`). Every upload endpoint already
  raises its own cap through the feature, so they keep working; step 3 lists all 11 and checks each.
- Refusals: one application log line per visitor, group and minute ("Refused 61st request to ko-fi in a minute from
  <address>"), plus a counter per group (refused in the last hour). NOT in the audit log: a flood would fill it
  (facts are kept). Captcha refusals log the group only.
- Existing slowdowns, `CaptchaPageLimit`, `LinkCheckLimit` and the 5 + 10 captcha rules stay untouched.
- Limits are in memory and reset on restart (same as today's). Memory is bounded: swept every N calls like
  `AttemptSlowdown` (flat work per call).

### Part 2: the risk warning (#6)

**Which switches it guards** (turning ON, or setting): MCP server, VRChat proxy, public calendar feed, Ko-fi, Patreon,
join gate On with captcha, public address (only an address that is not localhost or a private network address),
Discord account link page, Bluesky sign-in, first companion pairing code. The guard is written as a property of
each entry in `OutsideAccessList` ("needs acceptance: yes, switch: X"), and the write endpoints ask one service,
`OutsideAccess.RequireAsync`. A switch-on without acceptance is refused with 409 and error text "Accept the outside
access warning first." The settings pages open the warning instead of turning the switch on.

**One acceptance for all.** Stored in `Settings`: `OutsideAccessAcceptedAt`, `OutsideAccessAcceptedByUserId`,
`OutsideAccessWarningVersion`. The version goes up only when the list gains a feature or the wording changes, so
only a NEW kind of feature asks again; features accepted before stay on.

**Exact wording** (the owner asked for it, so it is allowed text; this is the whole of it):

> Title: Open Modbot to the internet?
>
> Turning this on lets anyone on the internet reach part of Modbot, not only signed-in staff.
>
> - Anyone who finds the address can flood it with requests and slow it down or knock it offline. Modbot limits how
>   fast one visitor can ask, but it cannot stop a big flood.
> - The address can be seen. Links in Discord messages, emails and calendars show it, so treat it as public. If
>   Modbot runs on your own computer or home network, your home address can be found from it.
>
> This covers: {the features that are on or being turned on, one per line}.
>
> You can take this back at any time. Taking it back turns all of these off again.
>
> [I understand the risk and accept]   [Cancel]

The withdraw button on the owner's page reads "Take back and turn these off". The two buttons are the only other
text.

**What accepting and taking back do:**
- Accept: sets the three columns, writes fact `OutsideAccessAccepted` (who, when, version, features listed).
- Take back: in one transaction clears the columns, turns off: MCP, proxy, public feed, Ko-fi, Patreon, captcha
  requirement (the join gate itself stays as set), Discord link page, Bluesky sign-in, and clears the public address
  (nothing is sent while it is empty, as documented at Settings.cs:1490-1503). Writes fact `OutsideAccessWithdrawn`
  with the list of what was turned off, plus the usual `SettingsChanged` fact for each switch. Companion devices
  already paired are kept but pairing codes cannot be made until accepted again.
- Audit log: two new fact types with plain names ("Opened Modbot to the internet", "Took back outside access") in
  `FactType.cs` and the audit naming text; shown to everyone who can read the audit log, with the actor.
- Already-on features (decided): stay on. The owner's page and the Settings top bar show "Outside access: not yet
  accepted" until the owner accepts. The first time the owner opens Settings after the upgrade the warning opens.
  A feature that was turned off after the upgrade needs the acceptance to come back on.
- The setup wizard asks for the same acceptance on the step where a public address is typed.

### Part 3: the owner's page (#19)

A page "Outside access" under Settings, Administrator only (it lists staff and keys). Read-only apart from the
accept and take-back buttons. One `GET /api/settings/outside` returns everything:

1. **Warning**: accepted by, when, version, or "Not accepted"; the accept or take-back button.
2. **How visitors are told apart**: the `MODBOT_PROXY` value, and the "all visitors look like one address" flag.
3. **What answers without a sign-in**: one row per group of `OutsideAccessList` (18): name, routes, switch (on /
   off / always), limit, size cap, refused in the last hour, last answered. Built from the list, so it cannot
   disagree with the code.
4. **Tokens and keys that are set**: Ko-fi token, Patreon secret and sign-in, captcha keys, Discord bot, Discord link
   client, Twitch secret, Bluesky key, calendar private link (with created date, from `CalendarFeed.CreatedAt`),
   public-instances secret. Shows set / not set only, never a value, plus the date where one is stored.
5. **Staff accounts**: name, roles, VRChat linked, created, last sign-in (`LastLoginAt`), disabled.
6. **API keys**: name, first characters (`Start`), who made it, permissions summary, created, expires, last used,
   revoked.
7. **Connected AI apps** (MCP) and **paired companions**: name, owner, created, last used / last seen.

**What "last used" needs stored.** Nothing new for the three kinds that matter: API keys (`LastUsedAt`), AI apps
(`McpConnection.LastUsedAt`), companions (`LastSeenAt`) already store it, at most once a minute, so the page says
"within a minute". What is not stored today is when a webhook, the private calendar link or the public feed last
answered: add one small table `outside_group_use` (group key, last answered at), written at most once a minute per
group by the same filter that applies the limit. Refused counts stay in memory (they are noise, not history).

## Order

1. Shared foundation: visitor address, the list, our limiter. Everything else is meaningless without them: limits
   keyed on a proxy's address would lock out every visitor at once, and the warning and page both read the list.
2. Part 1 limits and caps (#18). It protects the live site now, needs no owner decision, and changes nothing a
   moderator sees.
3. Part 2 warning (#6). Needs the list (to name the switches) and the owner's answers; it blocks future
   switch-ons, so it can wait for the answers while limits ship.
4. Part 3 page (#19). Reads the list, the limit counters, the acceptance and the stored last-used times, so it comes last
   (the issue itself says it builds on #18).
5. Docs and the CLAUDE.md rule with each part's last step; one testing pass at the end.

## Steps (one builder run each, one layer each)

Per CLAUDE.md: a builder checks that the work compiles (`dotnet build -c Release`, web typecheck/lint/build,
`dotnet ef migrations has-pending-model-changes`), writes tests, and does NOT run the suites or watch CI. Work goes to
`staging`. Names are plain words.

| # | Layer | What | Done when |
|---|---|---|---|
| 1 | Shared/Core | `VisitorAddress` + `MODBOT_PROXY` option (none, railway, cloudflare, one-proxy), copied from Cloud's `ClientAddress`; swap the three `RemoteIpAddress` reads (LoginHandler.cs:30, PairHandler.cs:90, ResetEndpoints.cs:148). Tests: spoofed header ignored under `none`; right-most entry under `railway`; Cloudflare range case; IPv6 | builds; tests written; no other `RemoteIpAddress` read left in Modbot.Api (grep) |
| 2 | Api | `OutsideAccessList` (18 groups, 75 routes, switches, limits, caps, secrets) + the test that walks `EndpointDataSource` and fails on an unlisted anonymous route. Short spec `.agent/specs/2026-12-05-outside-access-design.md` with the tables above | test lists exactly the routes in this plan's table (builder reconciles the 75 count and reports any difference) |
| 3 | Api | Size caps: host default 1 MiB; a `.CappedAt(bytes)` filter for the anonymous groups; 413 in the API's error shape. List all 11 existing upload endpoints and the large JSON ones (imports) and confirm each raises its own cap | tests: over-cap body gets 413 on each anonymous group; upload endpoints still set their cap (test per endpoint file) |
| 4 | Api | `RequestLimit` (clock-driven, swept) + `.LimitedTo(group)` filter on every anonymous group per the Part 1 table; 429 + `Retry-After`; refusal log line (once per visitor, group, minute) and per-group refused counter; health/ready 5 s cache; MCP unused-app cap | tests with a fake `IModbotClock`: Nth+1 request refused, window passes, other visitor unaffected, memory swept; Ko-fi good message never counted |
| 5 | Api | Wrong-attempt slowdowns where missing: `SetupCodeSlowdown` on the wizard (reuses `AttemptSlowdown`); failed secret check count on Ko-fi/Patreon; bad device token count on companion routes. Check `Modbot.Companion` for how it handles a 429 (back off, not retry in a loop) and fix there if needed | tests: wrong code slows like sign-in and a right code still works; companion test for 429 |
| 6 | Data/Core | Migration: `Settings` acceptance columns, table `outside_group_use`; fact types `OutsideAccessAccepted`, `OutsideAccessWithdrawn` (+ audit naming text) | `dotnet ef migrations has-pending-model-changes` clean; migration applies on a fresh and an upgraded database (Testcontainers test written) |
| 7 | Api | `OutsideAccess` service; `GET/PUT /api/settings/outside-risk` (accept, take back); the guard in the 10 write sites in the switch table (409 and message); take-back turns the list off in one transaction with facts; wizard step. Confirm the Discord link switch column here | tests: switch-on refused until accepted; accept then on; take back turns all off and writes facts; wizard path |
| 8 | Web | One warning dialog component with the exact wording; opened from each Settings page switch (MCP, proxy, calendar, supporters, Discord gate, public address, Integrations/wizard, companion pairing) and by the "not yet accepted" bar | typecheck, lint, build; browser check on localhost at desktop and phone width (done in the testing pass by the Sonnet tester) |
| 9 | Api | `GET /api/settings/outside` (sections 1-7); last-answered writes by the limit filter (once a minute per group); Administrator only | tests: shape, no secret value anywhere in the response (test greps the JSON for the seeded secrets), non-admin gets 403 |
| 10 | Web | The "Outside access" page (7 sections) and its link in Settings; no explanatory text beyond labels | typecheck, lint, build; tester checks the page in the browser |
| 11 | Docs + rule | Docs pages (below); CLAUDE.md standing rule | docs build; a docs page exists for the feature; rule text added |
| 12 | Testing pass | One agent (Sonnet) runs every suite, the web checks, the browser checks of steps 8 and 10, takes CI green on master | all green |

Steps 1-5 can ship before any owner answer. Steps 6-10 wait for the answers to the first three open questions below.

## Risks

- **Limits behind a shared proxy address.** With `MODBOT_PROXY=none` behind Railway or Cloudflare every visitor is the
  proxy, so one noisy visitor would refuse everyone. Mitigations: the mode setting; the owner's page flags it; in that
  case the limiter uses a looser shared bucket and says so in the log. The documented Railway instruction becomes
  "set MODBOT_PROXY=railway" (or `cloudflare`). Wrong mode the other way (header trusted when no proxy exists) lets one
  person look like many: so `none` is the default.
- **Locking out webhooks.** Modbot's only inbound webhooks are Ko-fi and Patreon (checked: Twitch is polled, Discord
  is the bot's own connection, neither calls in). Ko-fi/Patreon send from few addresses and may retry in bursts, so
  only failed secret checks are counted per visitor, and the route total (300/min) is far above any real payment
  rate. A good message is never refused for a visitor's earlier failures. If the owner later adds Discord or Twitch
  callbacks, they join the list with the same rule.
- **Companions on one network** (a venue, a household, several moderators behind one NAT): 600/min per visitor and the
  bad-token rule counts only failures; the companion must back off on 429 (step 5 checks).
- **A 1 MiB default breaking a large upload or import.** Step 3 lists every endpoint and tests each.
- **Taking back turns features off abruptly** (the captcha requirement stops mid-run; supporters stop being counted).
  The take-back button names what will be turned off before it acts (it is the same list as the warning).
- **Memory.** Per-visitor counters are swept with flat work per call; the unknown-visitor shared bucket bounds the
  worst case. Restart forgets counts (accepted, same as today).
- **A wrong `MODBOT_PROXY` value on the owner's host** is invisible until traffic arrives: the page's "all visitors look
  like one address" check is the only signal.
- **Privacy.** The captcha page promises its address is not kept; limiter memory only, no log line with an address for
  that group. The owner's page shows addresses only in the "refused" rows, to Administrators.
- **Open relay.** An anonymous visitor with their own VRChat cookie can use the proxy as a relay while it is on (by
  design; the gate paces it). Step 4's per-visitor limit narrows it; ending it entirely is a product choice, not in
  this plan.
- The owner's page is the first page that lists staff and keys together; Administrator only, and no secret value is ever
  returned (tested).

## Docs to update

Per CLAUDE.md, every feature gets a page or an update, plus one line on the section's overview.
- New `docs/content/docs/self-hosting/outside-access.mdx`: what answers without a sign-in (the 18 groups), the
  warning and how to accept and take back, `MODBOT_PROXY`, the limits table. One line in `self-hosting/index.mdx`
  and in the Introduction (`docs/content/docs/index.mdx`).
- `self-hosting/environment-variables.mdx`: `MODBOT_PROXY`. `self-hosting/railway.mdx`: set it.
- `api/errors.mdx`: 429 and 413 shapes for these routes; `api/keys.mdx` ("last used" within a minute and where to
  see it); `api/vrchat-proxy.mdx`: the proxy limits; Ko-fi/Patreon page under `integrations/`: failed-check limit;
  `companion/`: 429 behaviour and limits; `discord/` captcha page: the added per-visitor limit; calendar docs:
  public feed limit; `accounts/staff-accounts.mdx`: the owner's page lists accounts.
- `docs/content/docs/not-built-yet.mdx`: take off anything it lists that this builds (check in step 11).
- CLAUDE.md standing rule: "Anything that answers without a sign-in is added to `OutsideAccessList` in the same
  change, with a limit and a size cap; if a switch opens it, the switch needs the outside access acceptance. A test
  fails otherwise." Link previews: the new page is behind sign-in, so it carries only the app-wide tags.

## Decided

- One list in code drives limits, warning, owner's page and a test; it is the "rule".
- Our own clock-driven limiter, not ASP.NET's (standing rule: no system clock). Existing slowdowns and the captcha's
  5 per link and 10 links an hour are kept as they are.
- Visitor address from `MODBOT_PROXY`, default `none`; Cloud's address code is the base.
- Limits are per visitor address per minute with the numbers in Part 1 (NOT MEASURED, set in one options class); body
  cap default 1 MiB, tighter on anonymous groups.
- Webhooks count only failures; companions get a high limit and a bad-token rule.
- Refusals go to the application log (collapsed) and an in-memory counter, not the audit log.
- Acceptance and take-back go in the audit log (two new fact types); stored in `Settings` columns.
- The warning text is the wording above; version bumps only when the list or wording changes.
- A public address that is localhost or a private network address does not need the warning.
- Take-back turns the listed features off and clears the public address; the join gate itself stays.
- "Last used" is already stored for API keys, AI apps and companions; add only `outside_group_use` for webhooks and
  feeds.
- The page lives under Settings, Administrator only, read-only except accept and take back.
- Steps 1-5 may ship before the owner answers; 6-10 wait.
- Builders do not run the suites; one Sonnet testing pass at the end.

## Assumptions checked:

- "Only sign-in and forgot-password are slowed": WRONG. Pairing is slowed too (PairingSlowdown), and the captcha, the
  link check and the live sockets have their own limits. Checked in code.
- "No size caps": partly wrong. Ko-fi, Patreon, the proxy, clip upload and 8 other upload endpoints cap their bodies;
  the anonymous JSON routes (sign-in, MCP, captcha, link page) do not. No host default exists.
- "Behind a proxy visitors can be told apart": WRONG today. No forwarded-header handling exists in the self-hosted
  app; checked by search for UseForwardedHeaders, the environment variable and X-Forwarded in `src`.
- "Last used must be added": WRONG. Stored for API keys, MCP grants and companions; missing only for webhooks and feeds.
- "Discord and Twitch webhooks need limits": neither calls Modbot (Twitch is polled by TwitchLivePass; no Discord
  inbound route among the 75). Only Ko-fi and Patreon do.
- Not checked: real traffic figures (none exist; limits are NOT MEASURED), the exact column that switches on the
  Discord link page and Bluesky sign-in (step 7 confirms), whether `Modbot.Companion` already backs off on 429 (step 5
  checks), and the exact current count of 75 (step 2's test replaces it).
- The code was read on `staging` 302beba0c; other sessions share the checkout, so line numbers may move.

## Open questions for the owner

1. **One acceptance or one per feature?**
   Background: ten features can open the site. One warning lists them; per feature asks ten times with mostly the
   same words.
   A) One acceptance for all, asked again only when a new kind of feature is added.
   B) One acceptance per feature.
   Recommendation: A. The risk is the same for all of them (flooding, address seen), and it keeps the warning short.

2. **Features already on when this ships (for example the captcha gate, Ko-fi, MCP)?**
   Background: turning them off at upgrade would stop the join-gate captcha mid-run and stop supporters being counted.
   A) Leave them on; show "not yet accepted" on every settings page and the owner's page until accepted; they cannot be
      turned back on after being turned off without it.
   B) Leave them on, only show a one-time notice.
   C) Turn them off at upgrade until accepted.
   Recommendation: A.

3. **Who may accept, take back and see the owner's page?**
   Background: the page lists every staff account and key, so it is more sensitive than most settings.
   A) Administrators only.
   B) Anyone who can manage settings.
   Recommendation: A.

4. **Does issuing the first companion pairing code count as opening the site?**
   Background: a companion on another computer reaches the server from outside the home network, so it needs the site
   to be reachable, but it is not a switch and moderators pair often.
   A) Yes, the first code needs the acceptance (once; later codes do not).
   B) No, leave pairing out of the list.
   Recommendation: A, because pairing is the way 20 routes become useful to other computers.

Still open after these: nothing the plan depends on.

## Owner's answers (2026-12-05)

The answers are the go-ahead to build. All four are as recommended; nothing in the Design or Steps changes.

1. **Q1: A.** One acceptance for all features, asked again only when a new kind of feature is added.
2. **Q2: A.** Features already on stay on. "Not yet accepted" shows on every settings page and on the owner's page until accepted. Once turned off, a feature cannot be turned back on without the acceptance.
3. **Q3: A.** Administrators only (accept, take back, see the owner's page).
4. **Q4: A.** The first companion pairing code needs the acceptance (once; later codes do not).

Which steps belong to which issue: steps 1 to 5 are #18 (limits and caps); steps 6, 7 and 8 are #6 (the risk warning); steps 9 and 10 are #19 (the owner's page). Step 11 (docs and rule) and step 12 (testing pass) close each part.
