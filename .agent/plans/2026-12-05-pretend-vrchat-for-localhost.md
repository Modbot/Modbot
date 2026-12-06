# Pretend VRChat for the local stack

## Goal

A tester can start the docker compose stack at `http://localhost:8080`, point it at a **pretend VRChat**
that holds a made-up group (members, join requests, bans, roles, instances, calendar events, posts), and
exercise every page that reads or writes VRChat in a browser, before anything ships. The pretend side
accepts writes and has buttons for the tester: add a join request, put somebody in an instance, make the
next call answer 429. It cannot be switched on in a live deployment by accident.

Success looks like: the batch tester no longer writes "not run" for join requests, bans, roles, calendar
publish, instances and invites.

## What exists today

- **One door.** Everything reaches VRChat through `IVRChatGate` (`src/Modbot.VRChat/IVRChatGate.cs:26-135`):
  `ExecuteAsync<T>(endpoint, Func<IVRChat, ct, Task<ApiResponse<T>>>)`, `SignInAsync`, `ForwardAsync`,
  `FetchFileAsync`. Registered as a singleton at `VRChatServiceCollectionExtensions.cs:74-83`.
  Rules: foundation spec §4.1 (`2026-09-04-modbot-foundation-design.md:477-545`), `...WithHttpInfoAsync`
  only (§4.1.1, :547-572), sign-ins are scarce, 4 an hour (§4.1.2, :578-666), 429 is a cold stop (§4.1,
  :518), ids are opaque (§3.1.1, :386), no hard-coded capacities (§3.1, :375).
- **The base address is not configurable.** `VRChatClientFactory.Create` uses `VRChatClientBuilder`
  (`Session/VRChatClientFactory.cs:85-101`) and the builder has no base-path method (checked in the pinned
  `VRChat.API 2.21.1-nightly.41` docs: only `WithApplication/Credentials/Username/Password/Proxy/Timeout/
  TwoFactorSecret/UserAgent/AuthCookie`; `Directory.Packages.props:123`). The gate has an optional
  `apiHost` argument (`VRChatGate.cs:144,162`) used only for forwarded requests and the file fetch
  (`:383,:490,:590`); DI never passes it (`VRChatServiceCollectionExtensions.cs:74-83`), so it is
  `https://api.vrchat.cloud` (`VRChatGate.cs:58`).
- **Trap, already recorded.** Setting `Configuration.BasePath` on a built client does nothing: `ApiClient`
  captures its base address at construction and the request still goes to the real VRChat
  (`tests/Modbot.VRChat.Tests/Gate/SdkContractTests.cs:22-29`). The one working way is to build
  `ApiClient(http, baseUrl, handler)` by hand and call `VRChatClient.Create(configuration, twoFactorSecret,
  apiClient, http, handler)` (`SdkContractTests.cs:188-203`). Two more places read `BasePath` and are fine
  once it is right: `VRChatGate.cs:321` and `Announcements/InstanceAnnounce.cs:74` (a raw POST).
- **Cookie domain is a constant** `api.vrchat.cloud` (`VRChatClientFactory.cs:137`), so a stored cookie would
  not be sent to another host.
- **Picture addresses must be on `vrchat.cloud`** (`VRChatGate.cs:452-456`, `Files/VRChatFiles.cs:74-120`), so
  pictures served from a pretend host would be refused today.
- **Demo mode is the precedent for the guard and for swapping the gate.** `MODBOT_DEMO` is read from the
  environment because a database row would not give "can never be on by accident"
  (`Core/Configuration/ModbotEnvironment.cs:32-37`); `DemoMode.Decide` ignores it once the database was set
  up for real (`DemoMode.cs:84-91`); `Program.cs:354-357` replaces the gate with `DemoVRChatGate`
  (`Demo/DemoOutside.cs:31-85`), which refuses everything. Demo shows nothing live from VRChat; it does not
  help here.
- **Test stand-ins, all below the HTTP line.** `FakeVRChat` is an NSubstitute `IVRChat`
  (`tests/Modbot.VRChat.Tests/Fakes/FakeVRChat.cs:19-60`); `FakeGroups`, `FakeCalendar`, `FakeInstances`,
  `FakeInvites`, `FakeUsers`, `FakeWorlds` fill it (e.g. `FakeGroups.cs:26-70`: pages like VRChat, newest
  first, offset cap 7,500, status switches). `FakeVRChatGate` is a scripted gate for API tests
  (`tests/Modbot.Api.Tests/Fakes/FakeVRChatGate.cs:26`). `StubHttpServer` is a 115-line raw-socket loopback
  server, one canned answer per request (`Fakes/StubHttpServer.cs:14-33`). Nothing today is a stateful HTTP
  server. `tests/Modbot.TestSupport` has `FakeBluesky/Google/Twitch` (HTTP-style fakes for other services).
- **Saved real answers.** `tests/Modbot.VRChat.Tests/Fixtures/audit-log-entries-2026-09-13.jsonl`,
  `audit-log-shapes-2026-09-13.jsonl`; findings in `.agent/research/vrchat-audit-log-findings.md`,
  `-instance-findings.md`, `-user-object-findings.md`, `-public-profile-findings.md`, `-sdk-findings.md`;
  log lines in `.agent/research/vrchat-log-format.md`, `-log-events.md`, fixtures
  `.agent/research/fixtures/behaviour-2026-09-03.log` and `tests/Modbot.Companion.Tests/Fixtures/`.
- **explore/** probes the real API with the owner's own `.env` (`explore/Program.cs:17-27`). Owner-run only.
- **Compose** (`docker-compose.yml:15-57`): `modbot`, `postgres`, `seq`; ports bound to 127.0.0.1; config in
  the database, not the environment, except the few variables in `ModbotEnvironment`.
- Calls Modbot makes (about 45 operations; `Groups.*` 30, `Calendar.*` 6, `Users.*` 5, `Instances.*` 3,
  `Worlds.*` 2, `Authentication.*` 2, `Avatars.GetAvatar`, `Files.UploadImage`, plus the raw instance
  announce POST).

## Design

### Chosen approach: A, a small fake VRChat web server the real SDK is pointed at

| | A. Fake HTTP server | B. Second `IVRChatGate` |
|---|---|---|
| Real code exercised | The real `VRChatGate`, rate limiter, sign-in limit, cookie jar, cold stop, 401 re-login, the SDK's own request building and JSON reading, WAF classification, `InstanceAnnounce`'s raw POST | Only the code above the gate. Callbacks still need an `IVRChat`, so B must either hand-write ~45 operations of `IGroupsApi` etc. (the `FakeVRChat` approach) or throw |
| Catches | Wrong paths, wrong query names, a model the SDK cannot read, a 429 that is not treated as a cold stop, an unhandled 401 | Page logic only |
| Work | New small project plus about five code changes in the app (address plumbing) | Gate swap is trivial (`Program.cs:354`) but the `IVRChat` behind it is the same work as the server, with less checked |
| Failure it hides | None of the above | The gate is the thing most likely to break a page when VRChat misbehaves (spec §4.1); B would switch it off |
| Safety | The pretend code is a separate program that Modbot's image never contains | Pretend code ships inside the app |

Recommend **A**. It costs one thing B does not: the SDK has no base-path switch (see "What exists"), so the
client factory needs a second construction path for pretend mode. That is a small, tested change
(`SdkContractTests.cs:188-203` is the working recipe), and it is the only change in the app's VRChat code.

### Where it lives

- New program `src/Modbot.PretendVRChat` (ASP.NET minimal API, one process, in-memory state, no database).
  It is not referenced by `Modbot.Server`, and `Dockerfile` publishes only the server (builder checks the
  Dockerfile does not copy it into the runtime image).
- Compose: a separate file `docker-compose.pretend.yml` that adds a `pretend-vrchat` service and sets
  `MODBOT_PRETEND_VRCHAT=http://pretend-vrchat:8090` on `modbot`:
  `docker compose -f docker-compose.yml -f docker-compose.pretend.yml up -d --build`. The test page
  is published on `127.0.0.1:8090` only. The default `docker-compose.yml` is untouched.
- Serialises the SDK's own model classes (`Group`, `GroupMember`, `GroupJoinRequest`..., the same ones the app
  reads), so property names always match the pinned SDK. A hand-written JSON would drift from the SDK.
  Reuse (copy, with a cite) the paging and ordering rules already in `FakeGroups` (newest first, `n`/`offset`,
  offset cap, `startDate` inclusive) and the audit-log shapes in the saved real answers.

### Endpoints, in the order the pages need them

| Wave | Pages that need it | Operations |
|---|---|---|
| 1. Sign-in and group | Setup wizard VRChat step, Health, Settings VRChat card, every page's group header | `GET /auth/user` (password, then 2FA `POST /auth/twofactorauth/totp/verify`, then again), `GET /auth` (session check, `auth.verify`), `GET /users/{id}` (session check user), `GET /groups/{id}`, `GET /users/{id}/groups` and `.../groups/permissions` |
| 2. Members and moderation | Members, Join requests, Bans, Roles, Audit log, Users | `GetGroupMembers`, `GetGroupRequests`, `RespondGroupJoinRequest` (accept/reject/block), `GetGroupBans`, `BanGroupMember`, `UnbanGroupMember`, `KickGroupMember`, `GetGroupRoles`, `Create/Update/DeleteGroupRole`, `Add/RemoveGroupMemberRole`, `GetGroupAuditLogs`, `GetUser`, `GetPublicProfile` |
| 3. Instances and worlds | Instances page, instance pages, Worlds, head counts, announce | `GetGroupInstances`, `GetInstance`, `CreateInstance`, `GetWorld`, `SearchWorlds`, the raw announce POST (`Announcements/InstanceAnnounce.cs:74,110`), `GetAvatar` |
| 4. Calendar, posts, invites, gallery | Calendar (publish, update, delete, read back), Posts, Invites, Gallery | `Create/Update/Delete/GetGroupCalendarEvent(s)`, `Add/Update/Delete/GetGroupPost(s)`, `Create/Delete/GetGroupInvite(s)`, `Get/Add/DeleteGroupGalleryImage`, `UpdateGroup` |
| Later | Pictures, file upload, the forward/passthrough proxy | `Files.UploadImage`, `FetchFileAsync` (needs the picture-address rule opened for the pretend host), `ForwardAsync` |

Anything not built answers 404 with a plain line in the test page's request log ("not made yet:
GET /..."), so a tester sees a gap instead of a mystery.

### Starting data (the made-up group)

Plain, owner-readable names; ids are opaque strings of no fixed shape (§3.1.1), and the data includes at
least two ids that are **not** `usr_<uuid>` shaped, so id-validation bugs show up. Stable ids so a reset
gives the same group every time.

- One group, `Pretend Group`, a 200-person instance-size exemption on (capacity is data, §3.1), about 60
  members (not 300: the real limiter paces reads at about 0.2 requests a second, so a big list makes every
  first sync slow), 5 roles (owner, moderator, member, a role with and a role without moderation rights),
  owner and the signed-in "Pretend Modbot" account holding moderation rights.
- 6 join requests (one from a name with odd characters; one from a legacy-shaped id).
- 4 bans, one of them old; an audit log of about 150 entries built from the saved real shapes
  (`audit-log-shapes-2026-09-13.jsonl`), newest first.
- 3 live instances (public group, group-only, one full), 8 worlds, a few users with profiles, avatars by
  name only (no pictures in v1).
- 6 calendar events over the next four weeks, one weekly series, one made on VRChat's own site (so the
  "made on VRChat" path is exercised), plus 3 posts and 2 pending invites.
- The one sign-in account: fixed test username and password (written in the pretend project's README and in
  the compose file; they are pretend values and open nothing real), optional 2FA with a fixed secret,
  switchable from the test page.

### The tester's buttons (the test page)

A single plain page at `http://localhost:8090`, plain words, no explanatory paragraphs, and a JSON twin of
every button so the batch tester can drive it with `curl` or Playwright:

| Button | Does |
|---|---|
| New join request | Adds a request from a made-up person (optionally named) |
| Person joins an instance / leaves | Changes the instance's people count and its user list as VRChat would answer |
| New instance / close instance | Adds or removes a group instance |
| New member / member leaves / someone else bans a member | Changes the member list; the last adds an audit-log entry from another moderator |
| New audit entry | Appends a chosen entry type |
| Make the next calls fail | Pick a lane or "everything", pick 429, 401, 403, 500, Cloudflare block (403 with a WAF body), a slow answer, or a dropped connection; "next N calls" or "until I clear it" |
| End the session | Forgets the sign-in cookie so the next call is a 401 |
| Sign-in limit | Answer the next sign-in with 429 (tests the one-hour wait, §4.1.2) |
| Add a calendar event on VRChat's side | An event Modbot did not make |
| Reset | Back to the starting data |
| Request log | Every request seen, with method, path, status; filter "writes only". What the tester checks after pressing Accept in Modbot |
| State | Current members, requests, bans, instances, events (read-only view and `GET /pretend/state`) |

### The guard: impossible to switch on in a live deployment by accident

Layers, each enough to stop most mistakes; together they follow the demo-mode pattern (`DemoMode.cs:8-26`).

1. **Environment, not database.** `MODBOT_PRETEND_VRCHAT=<address>`, read in `ModbotEnvironment`
   beside `MODBOT_DEMO`, same justification (a row somebody can edit does not give "never by accident";
   `ModbotEnvironment.cs:32-37`). Unset means exactly today's behaviour.
2. **Address must be local.** Accepted only if the host is loopback, or the single-label name
   `pretend-vrchat`. Anything with a dot that is not an IP loopback is rejected, so `api.vrchat.cloud`,
   `vrchat.com` and any real host can never be the target.
3. **Not on a hosting platform.** `HostPlatform` (`Core/Configuration/HostPlatform.cs`, Railway, Fly,
   Render and others) must read self-hosted; otherwise the variable is ignored and one error line is logged.
4. **Not over a real deployment.** A `PretendVRChatMode.Decide(requested, hostIsLocal, databaseHasRealVRChatSignIn,
   databaseIsMarkedPretend)` mirroring `DemoMode.Decide`: if the database already holds a real VRChat sign-in
   (rows in `vrchat_sign_in_attempt` or a stored session from before the marker existed), the variable is
   ignored and logged. When it does turn on, a marker in `settings` records "this database was made with
   pretend VRChat".
5. **The other way round too.** A database carrying the marker, started without the variable, keeps the
   gate off (Unconfigured) with a plain health message ("This database was set up with pretend VRChat.
   Reset it before using a real account."). A pretend group id can never reach the live API.
6. **No way out to the real host.** In pretend mode the client factory builds the client for the pretend
   address, passes the same address as `apiHost` to the gate (`VRChatGate.cs:144,162`), and every client
   and the file client get a handler that throws on any request whose host is not the pretend host. Credentials
   typed into the wizard are only ever sent to the pretend server, which accepts only the fixed test account.
7. **Visible.** A fixed orange bar on every page, "Pretend VRChat is on", and `pretend: true` on the gate
   health read. Not removable by the user; no explanatory text.
8. **Not in the image.** The pretend server is a separate project and compose file; the app's Dockerfile,
   Railway build and the default compose file do not include it.
9. **Test.** A test per layer (variable set on Railway signature ignored; real sign-in in the database
   ignored; `api.vrchat.cloud` rejected; marker without variable keeps the gate off).

### How the batch tester would use it

1. Bring up the stack with the two compose files; open `http://localhost:8080` and sign in as `admin`
   (existing localhost rule in `CLAUDE.md`).
2. In the wizard (or Settings) enter the pretend username, password and, if the 2FA button is on, the
   fixed secret, and the group id the test page shows. The real gate signs in against the pretend server.
3. For each page: look, press the write, then check `http://localhost:8090` request log or
   `GET /pretend/state` for the matching write ("Accept -> `PUT /groups/.../requests/...` 200").
4. Failure checks: press "Make the next calls fail: 429", reload the page, confirm the banner and cold stop;
   clear it; confirm recovery.
5. Report lines say `checked on pretend VRChat`, never `works on VRChat`, so live checks stay a separate
   line the owner or a live-site pass still does.
6. Playwright (no sign-in to VRChat needed) works because the app's own sign-in is the only login.

### Companion side (logs): a later step, not v1

Joining an instance as Modbot's other half (join facts, "who is here", the overlay) comes from the
companion reading VRChat log lines, not from REST (`.agent/research/vrchat-log-format.md`,
`Modbot.Companion/LogReading/VRChatLogTail.cs`, `VRChatLogLineParser.cs`). REST only shows people count and
the instance list. So v1 buttons change what REST says; a "someone joined" log line needs the companion.
The pretend server can write real-shaped lines into a folder the companion tails, built from the saved
sample `behaviour-2026-09-03.log` (and `tests/Modbot.Companion.Tests/Fixtures/`). Not checked: whether the
companion lets its log folder be set from outside (`VRChatLogFolders.cs`); the later builder must read
that before promising it. Recommend a separate plan once v1 is in use.

## Decided

- Approach **A** (fake HTTP server), not B, for the reasons above.
- New project `src/Modbot.PretendVRChat`; compose file `docker-compose.pretend.yml`; the server and the page
  share one process; state in memory; reset button restores.
- Serialise SDK model classes rather than writing JSON by hand.
- Environment variable guard plus database marker; ignored on hosting platforms and over a real database;
  the app's own VRChat code gets only the address plumbing.
- Builders do not run the test suites or watch CI (`CLAUDE.md`, "Tests and CI come at the end"): every step
  compiles, writes tests, lists them as not run; the testing pass runs them.
- Rate limiter, sign-in limit and cold stop stay real in pretend mode; no pretend-only speed-ups
  (would hide real pacing bugs). Starting data is sized to keep first syncs short.
- Plain words in every name and in the page (`CLAUDE.md` naming rule): "pretend", "test page", "request
  log", "starting data", not fixtures, canary, seed, injection. No explanatory text on the page.
- Pictures, file upload, the forward/passthrough proxy and companion log lines are out of v1.
- Not a moderator-visible feature, so no page in `docs/content/docs/` (rule applies to what moderators see;
  the orange bar says "Pretend VRChat is on" only). Instructions live in the pretend project's README and a
  line in the batch tester's brief. If the owner wants the bar mentioned in docs, one line under
  self-hosting.
- Time in the pretend server comes from an injected `TimeProvider`; the app code keeps `IModbotClock`.
- No new real VRChat traffic: the pretend server never calls out; saved real answers are captured only by the
  owner running `explore/` (builders never use real credentials).

## Steps

Each is one builder run: compile (`dotnet build -c Release`, web typecheck/lint/build where touched,
`dotnet ef migrations has-pending-model-changes` for the marker), write tests, do not run them, push to
`staging`.

1. **The switch and its guard.** `MODBOT_PRETEND_VRCHAT` in `ModbotEnvironment`; `PretendVRChatMode` with
   `Decide`; the database marker (migration) and the real-sign-in check; host-platform and local-address
   rules; startup log line; gate health `pretend` flag; orange bar in the web app. No pretend client yet.
   *Accept:* tests for each of the nine guard cases written; builds clean; with the variable unset the
   app's behaviour is unchanged (no diff in registered services; `Program.cs:340-357` path identical).
2. **Aim the real client at the pretend address.** In pretend mode only, `VRChatClientFactory` builds
   `ApiClient`/`VRChatClient.Create` by hand for the address (recipe `SdkContractTests.cs:188-203`) keeping
   user agent, developer headers, timeout (`VRChatClientFactory.cs:85-121`); cookie domain follows the host
   (`:137`); gate gets `apiHost` (`VRChatServiceCollectionExtensions.cs:74-83`); the throw-on-other-host
   handler. *Accept:* a test builds the client in pretend mode against `StubHttpServer` and shows requests
   land there (and none go to `api.vrchat.cloud`, by the throwing handler); the foundation rule "only the
   factory builds clients" still holds (grep).
3. **Skeleton server + wave 1.** Project, compose file, test page shell, request log, sign-in with and
   without 2FA, session check, group, members list (paged), the unbuilt-endpoint 404 line, starting data
   for the group. *Accept (hands, localhost):* wizard VRChat step signs in against the pretend server,
   Health shows healthy and "Pretend VRChat is on", Members lists the starting members; a restart keeps the
   session (no second sign-in in the request log).
4. **Wave 2: moderation.** Join requests (list, accept, reject, block), bans, kick, roles and role
   assignment, audit log (with entries that writes add), user and public profile. *Accept (hands):*
   Accept a request in Modbot, the request log shows the write and the member appears on the next sync;
   ban then unban; audit page shows the entries.
5. **Wave 3: instances and worlds.** Group instances, get instance (people count, user list), create
   instance, worlds, announce POST, avatar by name. Buttons: person joins or leaves, new or closed instance.
   *Accept (hands):* Instances page lists three, Join button changes the count on the next poll, "full"
   instance shows from data not a constant.
6. **Wave 4: calendar, posts, invites, gallery.** Create, update, delete and read back calendar events
   (including a series and an event made on VRChat's own site), posts, invites, gallery, group update.
   *Accept (hands):* publish a calendar event from Modbot, it appears in the pretend state and reads back
   without duplicating; delete removes it; a post and an invite round trip.
7. **The buttons.** Everything in the buttons table: join request, member changes, instance changes, audit
   entry, failure switches (429, 401, 403, 500, Cloudflare, slow, dropped; lane or all; count or until
   cleared), end session, sign-in limit, reset, JSON twins. *Accept (hands):* a 429 on one lane stops that
   lane and not the others and clears on "clear"; 401 triggers a session check, not a password sign-in;
   sign-in 429 shows the one-hour banner (§4.1.2); reset restores the starting data.
8. **Keep it honest.** Same-questions tests: the existing gate/sync tests' key cases (paging, offset cap,
   429 as response, 401 renewal) run against an in-process pretend server through the real SDK; shape tests
   compare the pretend server's answers with saved real answers where they exist (property names and
   nesting); `explore/` gets a `capture` command that saves a real answer to `tests/.../Fixtures/` with
   names scrubbed (owner runs it). *Accept:* tests written; the contract test list names each endpoint and
   its saved answer or "none yet".
9. **Batch tester recipe.** README in the pretend project (bring-up command, test account, group id, what
   the buttons are for); a short brief the batch tester pastes; update any existing tester instructions
   that say "VRChat pages: not run". *Accept:* a fresh Sonnet tester (not Opus) follows it end to end on a
   clean checkout: wizard, one write per wave, one failure switch; reports each as `checked on pretend VRChat`.
10. **Later (own plans):** pictures and uploads (open the picture rule for the pretend host only in pretend
    mode), companion log lines, the forward proxy, optionally running it in CI for an end-to-end smoke.

## Risks

- **The pretend server drifts from real VRChat.** It is built on the SDK's models (so names cannot drift
  from the SDK) but the SDK is not VRChat. Mitigation: step 8 shape tests against saved real answers, a
  `capture` command so each new endpoint can get a real sample, the findings files kept as the written
  record of surprises (e.g. `Instance.Users` empty for non-owners, `.agent/research/vrchat-sdk-findings.md:§4`),
  and report wording "checked on pretend VRChat". A pass here is never a claim about the live API.
- **Pretend modes hide real rate limits.** A pretend 429 is a switch; VRChat's real limits are opaque and
  punitive (§4.3). Pretend checks cover the code path, not the numbers.
- **SDK address trap.** If the factory sets only `BasePath`, requests silently go to the real VRChat. Step 2's
  throwing handler and test are the safety net; keep them permanently.
- **Accidental live use.** Mitigated by the nine layers; the remaining way is an operator deliberately
  running the pretend compose file against a real database, which the real-sign-in check refuses.
- **Duplicate logic.** Paging copied from `FakeGroups`. Accept for v1; if both change often, move the shared
  rules into a library referenced by both (later).
- **Sign-in limit on restarts.** The gate counts sign-ins in its own database (4 an hour, §4.1.2); many
  restarts with a cookie that does not match can burn it against the pretend server. Cookie domain follows
  the pretend host (step 2) so stored sessions survive restarts; the "sign-in limit" button tests the wait.
- **Size of the first run.** Waves are separate, so the page set that works grows step by step; each wave
  is useful alone.
- **Docs rule.** Not applicable to moderators, but if the orange bar is mentioned in published docs the
  Introduction rule (`CLAUDE.md`, "Docs") needs the usual overview line; avoided by keeping docs inside the
  project README.

Assumptions checked: SDK builder has no base-path method (read the pinned package's xml docs) and
`BasePath` on a built client does not redirect (recorded in `SdkContractTests.cs:22-29`, not re-run);
the gate's `apiHost` is not passed by DI (`VRChatServiceCollectionExtensions.cs:74-83`); demo mode's gate
swap and guard exist as described (`Program.cs:354-357`, `DemoMode.cs:84-91`); `FakeGroups` and friends
are in-memory `IVRChat` substitutes, not HTTP (read); the call list was counted by grep (about 45, direct
`vrchat.<Api>.<Op>WithHttpInfoAsync` forms only; indirect forms may add a few); not checked: whether the
companion's log folder can be set from outside, whether the Dockerfile copies all of `src/`, and the
exact setting the real-sign-in check should read (builder confirms in step 1); nothing was run.

## Open questions for the owner

1. **New environment variable.** `ModbotEnvironment` says "do not add another without the same
   justification" (`:22`); demo mode is the precedent and the guard needs it (a database row is editable).
   A. Add `MODBOT_PRETEND_VRCHAT` (recommended). B. No variable: pretend only through a build of the
   server with the address baked in (heavier, a second image, harder to prove it is absent from live).
2. **Where the buttons live.** A. On the pretend server's own page at `localhost:8090` (recommended: no
   UI text in the app, nothing of it ships in the app). B. As a panel inside Modbot's own pages behind the
   orange bar (convenient, but puts pretend code and text in the live app, against the UI-text rule).
3. **CI.** A. Local only for now (recommended; no Actions minutes). B. Also run an end-to-end smoke in CI
   after step 8. C. Run the contract tests in CI only (cheap, they are plain tests).
4. **Companion logs.** A. Separate later plan (recommended). B. Include a first version in this one (adds
   a step and an unchecked companion setting).
5. **Starting data size.** A. About 60 members and a 150-entry audit log (recommended; quick first sync at
   the real pace). B. A few hundred members to test paging pages and the 7,500 offset cap.

## Owner's answers (2026-12-05)

The owner approved building this first ("unblocks every tester run"). The five open questions were
settled by the driver on the recommended options:

1. Switched on by a new environment variable, not a separate image.
2. The tester's buttons live on the pretend server's own page.
3. Local only for now; no CI job.
4. Companion log lines are a separate, later plan.
5. Starting data: about 60 members.
