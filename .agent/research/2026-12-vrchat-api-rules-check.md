# Modbot against VRChat's API rules of 6 October 2026

**Outcome (2026-12-06):** the own-session proxy mode was removed (commits `5a91d268a`, `db037861f`).
The service-account mode is kept; how the rules apply to it is still unclear.

Checked 2026-12-06 against `origin/staging` at `43b8bc65f`. At the time of the check, research only: no behaviour changed. The
owner decides what to do about the proxy mode after reading this.

## Where the rules were read

| Page | Used for |
|---|---|
| https://hello.vrchat.com/creator-guidelines (page says "Updated: October 6, 2026") | The "API Usage / Bots" section, quoted below word for word. Fetched as HTML and read as text, not from a summary. |
| https://vrchat.community/ (linked from that section as "unofficial documentation") | The only API page the section points to. Opened (HTTP 200); it holds the generated API reference and the SDK list. Its front page states no usage rules of its own beyond sending readers to the Creator Guidelines. Its FAQ page was fetched but its text was not read for this check. |

No other API page is linked from the section. "Abuse of the API may result in account termination" is a
sentence a helper reported from vrchat.community; it was **not** re-checked word for word here, so it is not
relied on below.

## The rules, word for word

From https://hello.vrchat.com/creator-guidelines, section "API Usage / Bots" (numbering is mine):

> VRChat does not document its API for public usage. Endpoints may be added or removed, change format, or change locations with no warning or notification.
> However, our community has created unofficial documentation of our API. While that project is not officially sanctioned, the project tends to be accurate and respectful of our rules. [...] Any usage of this linked unofficial documentation is done so at your own risk.
> You may interact with our API or write applications to interact with our API as long as you follow some general guidelines.

- **R1** "Don't be malicious. If you're doing something disruptive, we will moderate you and all users of your application."
- **R2** "Do not create or use software, scripts, or applications that upload content such as worlds, avatars, or other similar asset types on a user's behalf, whether server-hosted or client-run."
- **R3** "Do not request log-in information from users in any situation." / "You should never ask for or store someone's VRChat credentials. This includes usernames, passwords, login or auth tokens, and/or session data." / "Since we do not offer oAuth at this time, we know this offers some serious challenges in developing certain applications. Regardless, please do your best to respect this guideline in order to keep users safe."
- **R4** "Do not submit repeated, unmetered requests." with four bullets:
  - **R4a** "Cache data when appropriate, especially for data that doesn't change often."
  - **R4b** "Handle standard HTTP error codes appropriately. If you get a 429, do not keep knocking, or the door will knock back."
  - **R4c** "Rate limit and implement some type of back-off for handling errors."
  - **R4d** "Do not schedule regular API calls (polling, etc) based on fixed clock intervals (top of every minute, etc). If your tool becomes popular, this will cause synchronized spikes of traffic. Add a random offset or use the tool start time as your zero-time instead."
- **R5** "Applications must identify themselves properly using the User-Agent request header. Failing to identify yourself clearly or identifying yourself improperly will result in moderation action." / "Use this format: applicationName/Version contactInfo" / "For example: VRCAPIApp/1.5.1 contact@example.com"
- **R6** "Do not act on behalf of another user. If a user account is interacting with our API, we assume that the interaction comes from the user's device and IP. Breaking that assumption will prompt moderation actions."
- **R7** "We do not offer support for using the API with non-official applications. Please do not contact our Support team with questions regarding our API!"

## Verdicts at a glance

| # | Rule | Place | Verdict |
|---|---|---|---|
| 1 | R6, R3 | Proxy, "your own VRChat session" mode | **Conflicts** (R6); **unclear** (R3) |
| 2 | R2, R6 | Proxy, service-account mode | **Unclear**, leaning conflicts for writes and uploads |
| 3 | R4 | Proxy pacing | Fine for what Modbot sends; **unclear** for caller-chosen polling |
| 4 | R2 | Member pictures into the group gallery | **Unclear**, leaning conflicts |
| 5 | R2 | Calendar cover and post pictures | **Unclear** (same reading as 4, but the person who picked the picture presses the button) |
| 6 | R3 | Setup wizard keeping the Modbot account's sign-in | **Unclear** |
| 7 | R3 | Moderators linking their VRChat account | Fine |
| 8 | R5 | User-Agent | Fine (SDK-built string not read) |
| 9 | R4d | Random offsets on sync | Fine |
| 10 | R4b | Stopping on a 429 | Fine |
| 11 | R4a, R4c | Caching, pacing | Fine |
| 12 | R1, R7 | Not malicious; no support requests | Fine |

## 1. Proxy, own-session mode (R6, R3)

What it does. A request to `/api/proxy/vrchat/{path}` that carries an `auth` cookie not shaped like a
Modbot key is treated as somebody's own VRChat session and is forwarded to `api.vrchat.cloud` with that
cookie:

- `src/Modbot.Api/Features/Proxy/VRChatProxyCallers.cs:76-81` reads the `auth` cookie and returns `OwnCookie` for anything that is not a Modbot key. No Modbot account or permission is needed (spec `.agent/specs/2026-09-17-vrchat-proxy-and-moderator-buckets-design.md`, item 5: "No Modbot account is involved, so no permission applies"). The route is anonymous (`VRChatProxyEndpoints.cs:58-60`), so anyone who can reach the server and has the switch on can use it.
- `src/Modbot.VRChat/Proxy/VRChatProxyCall.cs:101-103` copies the caller's `Cookie` header onto the outgoing request; `:142` hands any `Set-Cookie` back.
- `src/Modbot.VRChat/VRChatGate.cs:361-401` sends it from the Modbot server, through the operator's egress proxy if one is set (`ClientWithoutCookies(connection)`, `:365`), with Modbot's own User-Agent (`:386`).
- The switch is off by default and answers 404 when off (`VRChatProxyEndpoints.cs:106-112`); it is turned on in `VRChatProxySettingsEndpoints.cs:46-103` by someone with Manage settings.

**R6 verdict: conflicts.** The rule says VRChat assumes "the interaction comes from the user's device and
IP", and that "Breaking that assumption will prompt moderation actions." In this mode a person's session is
used from a server's address, not their device. That is the case the rule describes. The code's own
comments say the request "goes out with their cookie and nothing of Modbot's" (`VRChatProxyCallers.cs:20-23`),
which is also the reason it is not hidden: VRChat sees the person's account on the operator's IP. The
moderation lands on the person's account, not on the Modbot account.

**R3 verdict: unclear.** The rule forbids to "ask for or store" session data. Modbot does not ask (the
caller's own client library sends it) and the code says it is "never read, stored or logged, only
forwarded" (`VRChatProxyCallers.cs:50-51`). The cookie is, however, received by and held in memory by a
server the person does not run, and the passthrough lane's logging was not read line by line for this
check (the gate logs `endpoint.Class`, operation, status and time at `VRChatGate.cs:395-397`, not headers).
A strict reading of "session data" and "someone's ... auth tokens" would count receiving it. VRChat has said
nothing either way, so the cautious reading would count it.

## 2. Proxy, service-account mode (R2, R6, R4)

What it does. A Modbot API key (header or as the `auth` cookie value) makes the forwarded request go out
as the group's VRChat account through the gate (`VRChatGate.cs:315-353`): any path, any of GET, POST, PUT
and DELETE (`VRChatProxyEndpoints.cs:62-65`), with the body forwarded as sent (`VRChatProxyCall.cs:113-122`)
and its content type kept. The caller needs the `UseVRChatProxy` permission and a linked VRChat account
(`VRChatProxyCallers.cs:92-101`).

- **R6: unclear.** The people calling are Modbot users with the permission, acting through the group's
  account, which is the account the operator set up for that purpose. They are not using another person's
  account. But "do not act on behalf of another user" can be read to cover several people driving one
  account from tools of their own, and the proxy's stated aim is that "a script, a tool or a VRChat client
  library" can use "the group's service account without holding its password" (`VRChatProxyEndpoints.cs:20-22`).
- **R2: unclear, leaning conflicts for writes.** Nothing in the proxy limits which endpoint is forwarded, so
  a caller can reach file-upload and content-creation endpoints. The body is capped at 1 MiB on the way in
  (`VRChatProxyEndpoints.cs:47`, `:197-198`; the 4 MiB in `VRChatProxyCall.cs:54` caps VRChat's answer, not the
  request), and the code comment says "uploads are not what the proxy is for" (`VRChatProxyCall.cs:50-53`),
  but nothing blocks a multipart request under 1 MiB. Which forwarded writes count as "upload content ...
  on a user's behalf" is not something the rule says.
- **R4: see section 3.**

## 3. Proxy pacing (R4)

Forwarded requests are metered: the service account goes through the shared gate (same session, jar,
limiter, 401 renewal and cold stop, `VRChatGate.cs:308-314`); the own-cookie lane has its own limiter class
`ProxyPassthrough` and reports statuses back to it (`:367-399`). A rate limit from Modbot's own pacing is
returned to the caller as 429 (`VRChatProxyEndpoints.cs:182-189`).

- **Fine** for what Modbot itself sends: it is metered and a 429 stops the lane.
- **Unclear** for R4d and R4a: the caller chooses when to call, so a script that polls on the minute through
  the proxy produces fixed-clock traffic from Modbot's address, and the proxy does not cache or add an
  offset. Whether VRChat holds the operator responsible for a caller's schedule is not stated.

## 4. Member pictures into the group gallery (R2)

Flow. A member posts a picture in a Discord channel; Modbot keeps it as a waiting submission. When staff with
Manage group gallery press Add (`GroupGallerySubmissionEndpoints.cs:125-252`, permission at `:252`), Modbot:

1. checks Settings → VRChat → picture uploads is on and the account is not known to lack VRChat+ (`:171-175`);
2. uploads the member's picture as the Modbot account, `POST /file/image` with purpose Gallery
   (`:180`; `src/Modbot.VRChat/Files/VRChatPictureUploads.cs:106-125`);
3. adds it to the chosen group gallery (`:203`; `src/Modbot.VRChat/GroupPage/GroupGalleries.cs:67-77`).

Both calls are once per press, not retried (`:184`). The member is not signed in to VRChat and never gives
Modbot anything but the picture. Listing and removing images are reads and a delete
(`GroupGalleryEndpoints.cs:43-197`) and are not uploads.

**Verdict: unclear, leaning conflicts.** R2 names "worlds, avatars, or other similar asset types". A gallery
picture is an image file, not a world or an avatar, so the literal list does not name it. But the rule's
words are "upload content ... on a user's behalf, whether server-hosted or client-run", and here a
server-hosted app uploads a member's picture under another account. The "other similar asset types" cannot
be settled from the text, and VRChat answers no questions about its API (R7), so the cautious reading is that
this is covered.

## 5. Calendar cover pictures and post pictures (R2)

The same upload call is used when staff pick a cover picture for a calendar event
(`src/Modbot.Api/Features/Calendar/CalendarEndpoints.cs:958`) and when a post carries a picture to VRChat
(`src/Modbot.Api/Features/Posts/PostEndpoints.cs:882`; `src/Modbot.VRChat/Posts/PostVRChatSender.cs:589`).
The picture comes from the person pressing the button, who is a staff member of the group, and goes up
under the Modbot account because "VRChat files belong to an account, not to a group"
(`VRChatPictureUploads.cs:25-27`).

**Verdict: unclear.** Same reading as section 4, with a weaker case for "on a user's behalf" since the person
who chose the picture is acting for the group, not handing it to Modbot to post for them. If section 4 is
treated as covered, this one rests on the same words and is at least exposed to the same reading.

## 6. Setup wizard keeping the Modbot account's sign-in (R3)

`src/Modbot.Api/Features/Onboarding/VerifyVRChat/VerifyVRChatHandler.cs:50-103` asks for a VRChat
username, password and optional authenticator (TOTP) secret and stores them encrypted
(`:87-89`, `protector.Protect`). The session cookie the gate then gets is stored too (cleared at `:94`,
which implies it is kept). Modbot signs in with them to keep the account's session
(`src/Modbot.VRChat/Session/VRChatClientFactory.cs:85-96`, `:114-115`).

**Verdict: unclear.** R3 is "Do not request log-in information from users in any situation" and "never ask
for or store someone's VRChat credentials ... usernames, passwords, login or auth tokens, and/or session
data". The person who runs Modbot types in the login for an account they run for the group; it is not a
member's or moderator's account. If the rule means "other people's credentials", this is fine. If "users"
includes the operator, which is the literal reading of "in any situation", it conflicts. VRChat's own
sentence about OAuth ("this offers some serious challenges in developing certain applications") reads like
an acknowledgement that some apps cannot avoid it, and asks for best effort ("please do your best to
respect this guideline"). Modbot has no other way to hold a session: the whole product depends on it.
The password and the TOTP secret are the more sensitive part of this than the cookie.

## 7. Moderators linking their VRChat account (R3)

`src/Modbot.Api/Features/Auth/VRChatLink/VRChatLinkEndpoints.cs` links a moderator by a code they put in
their VRChat bio, which Modbot reads (`VRChatBioCheck`); at most 6 checks per code
(`MaxChecksPerCode`, `:65`), code valid for 30 minutes (`:63`). No password, token or cookie is asked for.
**Fine.** (The file was grepped, not read in full.)

## 8. User-Agent (R5)

- Service-account requests: the SDK client is built with `WithApplication(name, version, contact)`
  (`VRChatClientFactory.cs:85-87`); the contact is the operator's email, or the developer's if there is none
  (`:130-134`). Two developer headers ride on every request (`:120-121`).
- Passthrough requests: `$"{ApplicationName}/{ApplicationVersion} {DeveloperContactEmail}"`
  (`VRChatGate.cs:167`), which is exactly `applicationName/Version contactInfo`.

**Fine.** Not verified: the exact string the SDK builder writes for the first case (the SDK source is not in
this checkout, so the shape `Modbot/<version> <email>` is assumed from the builder call). Also not checked:
the file and image fetch and `InstanceAnnounce.cs:76-77`, which copy the session's User-Agent.

## 9. Random offsets on sync (R4d)

`src/Modbot.VRChat/Scheduling/DesyncedSchedule.cs` paces each sync as
`processStart + randomOffset(type) + n × interval ± jitter`; its comment says why (lines 5-28). Jitter
fractions are limited to 0 to 0.5 of the interval (`SyncPacingDocument.cs:335-337` and the three like it).
**Fine** for syncs. Not covered: things that fire from a person's press or a calendar time rather than from a
sync (a post going out at a set time is a one-off write, not polling).

## 10. Stopping on a 429 (R4b)

`src/Modbot.VRChat/VRChatGate.cs:787-794`: a 429 puts the session in `RateLimited`, the bucket is cold-stopped
and "nothing will be retried". The file fetch does the same without a bucket (`:531-543`). Uploads are never
retried by the endpoints that call them (`GroupGallerySubmissionEndpoints.cs:184`). The standing rule
"Never retry a 429" is in `CLAUDE.md`. **Fine.**

## 11. Caching and back-off (R4a, R4c)

Groups, galleries and member profiles are read from Modbot's own database, not re-asked
(`GroupGalleryEndpoints.cs:24-28`, `:202-204`); every VRChat call goes through the limiter with a per-class
ceiling (`src/Modbot.VRChat/RateLimiting/RateLimitOptions.cs`, for example uploads at one a minute, `:687-689`). **Fine** as far
as read. Not measured: some limits are marked NOT MEASURED in that file.

## 12. R1 and R7

Nothing in what was read is disruptive in intent, and nothing in it contacts VRChat Support. `CLAUDE.md`
tells builders to look a limit up and use a cautious placeholder rather than ask. **Fine**, as far as read.

## Rules that were unclear, and why

1. **R2, "other similar asset types".** The list names worlds and avatars; an ordinary picture is not on it,
   and nothing else in the section says whether it counts. Sections 4 and 5.
2. **R2 and R6, "on a user's behalf" / "another user".** The text does not say whether several people using
   one group account, or a staff member's picture sent under the group's account, is "on behalf of". Sections
   2, 4 and 5.
3. **R3, "users" and "someone's".** Whether the operator who runs Modbot is one of the "users", and whether
   the group's own account is "someone's". Section 6.
4. **R3, "store" versus "forward".** Whether receiving a session cookie in order to pass it on is "asking
   for" or "storing" it. Section 1.
5. **R4, who owns a caller's schedule.** Whether a proxy operator answers for the polling of the people who
   use the proxy. Section 3.

VRChat answers no questions about its API (R7), so none of these can be settled by asking.

## What was not checked

- No tests, no build, no running Modbot: this is a reading of source and of the rules page.
- Other places that send to VRChat (invites, bans, announcements, instance tools, the web app's picture
  proxy `VRChatImagesProxied`) were not walked for these rules.
- The proxy's passthrough logging was not read in full; the rule 3 verdict in section 1 rests on the code
  comments and the gate's log line at `VRChatGate.cs:395-397`.
- vrchat.community was opened but its FAQ text was not read.
